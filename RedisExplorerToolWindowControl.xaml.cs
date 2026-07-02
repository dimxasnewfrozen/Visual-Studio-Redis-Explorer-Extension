using Microsoft.VisualStudio.Shell;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using StackExchange.Redis;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace RedisExplorer
{
    /// <summary>
    /// Interaction logic for RedisExplorerToolWindowControl.
    /// </summary>
    public partial class RedisExplorerToolWindowControl : UserControl
    {
        private const int MaxEditableElements = 1000;

        private ConnectionMultiplexer _redis;
        private int _selectedDb;

        private string _currentKey;
        private RedisType _currentType;
        private bool _isNewUnsavedKey;

        private readonly ObservableCollection<HashRow> _hashRows = new ObservableCollection<HashRow>();
        private readonly ObservableCollection<ListRow> _listRows = new ObservableCollection<ListRow>();
        private readonly ObservableCollection<SetRow> _setRows = new ObservableCollection<SetRow>();
        private readonly ObservableCollection<ZSetRow> _zsetRows = new ObservableCollection<ZSetRow>();
        private readonly ObservableCollection<ConnectionProfile> _profiles = new ObservableCollection<ConnectionProfile>();
        private List<string> _originalHashFields = new List<string>();

        /// <summary>
        /// Initializes a new instance of the <see cref="RedisExplorerToolWindowControl"/> class.
        /// </summary>
        public RedisExplorerToolWindowControl()
        {
            this.InitializeComponent();

            ProfileComboBox.ItemsSource = _profiles;
            foreach (var profile in ConnectionProfileStore.Load().OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
                _profiles.Add(profile);
        }

        #region Connection

        private void ProfileComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!(ProfileComboBox.SelectedItem is ConnectionProfile profile)) return;

            HostTextBox.Text = profile.Host;
            PortTextBox.Text = profile.Port.ToString(CultureInfo.InvariantCulture);
            DbComboBox.SelectedIndex = profile.Database;
            PasswordBox.Password = PasswordProtector.Unprotect(profile.ProtectedPassword) ?? string.Empty;
            UseSslCheckBox.IsChecked = profile.UseSsl;
        }

        private void SaveProfileButton_Click(object sender, RoutedEventArgs e)
        {
            var name = ProfileComboBox.Text.Trim();
            if (string.IsNullOrEmpty(name))
            {
                StatusText.Text = "Enter a profile name to save.";
                return;
            }

            if (!int.TryParse(PortTextBox.Text.Trim(), out var port))
            {
                StatusText.Text = "Invalid port.";
                return;
            }

            var profile = _profiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (profile == null)
            {
                profile = new ConnectionProfile { Name = name };
                _profiles.Add(profile);
            }

            profile.Host = HostTextBox.Text.Trim();
            profile.Port = port;
            profile.Database = DbComboBox.SelectedIndex;
            profile.UseSsl = UseSslCheckBox.IsChecked == true;
            profile.ProtectedPassword = PasswordProtector.Protect(PasswordBox.Password);

            ConnectionProfileStore.Save(_profiles);
            ProfileComboBox.SelectedItem = profile;
            StatusText.Text = $"Profile \"{name}\" saved.";
        }

        private void DeleteProfileButton_Click(object sender, RoutedEventArgs e)
        {
            if (!(ProfileComboBox.SelectedItem is ConnectionProfile profile))
            {
                StatusText.Text = "Select a saved profile to delete.";
                return;
            }

            _profiles.Remove(profile);
            ConnectionProfileStore.Save(_profiles);
            ProfileComboBox.Text = string.Empty;
            StatusText.Text = $"Profile \"{profile.Name}\" deleted.";
        }

        private void ConnectButton_Click(object sender, RoutedEventArgs e)
        {
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    await ConnectAsync();
                }
                catch (Exception ex)
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    StatusText.Text = $"Connection failed: {ex.Message}";
                    SetDisconnectedState();
                }
            }).FileAndForget("RushdownRedis/Connect");
        }

        private async Task ConnectAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            var host = HostTextBox.Text.Trim();
            if (!int.TryParse(PortTextBox.Text.Trim(), out var port))
            {
                StatusText.Text = "Invalid port.";
                return;
            }

            var dbIndex = DbComboBox.SelectedIndex;

            ConnectButton.IsEnabled = false;
            StatusText.Text = $"Connecting to {host}:{port}...";

            try
            {
                _redis?.Dispose();
                _redis = null;

                var options = new ConfigurationOptions
                {
                    EndPoints = { { host, port } },
                    AbortOnConnectFail = false,
                    ConnectTimeout = 5000,
                    ConnectRetry = 2,
                    DefaultDatabase = dbIndex,
                    Ssl = UseSslCheckBox.IsChecked == true
                };

                var password = PasswordBox.Password;
                if (!string.IsNullOrEmpty(password))
                    options.Password = password;

                _redis = await Task.Run(
                    () => ConnectionMultiplexer.ConnectAsync(options)).ConfigureAwait(true);

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                _selectedDb = dbIndex;

                var server = _redis.GetServer(host, port);
                var pingTime = await _redis.GetDatabase().PingAsync();

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                var tlsSuffix = options.Ssl ? " · TLS" : string.Empty;
                StatusText.Text = $"Connected. Ping: {pingTime.TotalMilliseconds:F1}ms · Redis {server.Version} · DB {dbIndex}{tlsSuffix}";
                StatusDot.Fill = Brushes.LimeGreen;
                ConnectButton.Content = "Reconnect";

                DisconnectButton.IsEnabled = true;

                DataTab.IsEnabled = true;
                MainTabs.SelectedItem = DataTab;

                await LoadKeysAsync();
            }
            catch (Exception ex)
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                StatusText.Text = $"Connection failed: {ex.Message}";
                SetDisconnectedState();
            }
            finally
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                ConnectButton.IsEnabled = true;
            }
        }

        private void SetDisconnectedState()
        {
            StatusDot.Fill = Brushes.IndianRed;
            DataTab.IsEnabled = false;
            MainTabs.SelectedItem = ConnectionTab;
            KeyTree.Items.Clear();
            KeyInfoText.Text = string.Empty;
            KeyCountText.Text = string.Empty;
            HideEditors();

            DisconnectButton.IsEnabled = false;
        }

        #endregion

        #region Key tree

        private void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    await LoadKeysAsync();
                }
                catch (Exception ex)
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    KeyCountText.Text = $"Refresh failed: {ex.Message}";
                }
            }).FileAndForget("RushdownRedis/Refresh");
        }

        private void NewKeyButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new NewKeyDialog { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true) return;

            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    await StartNewKeyAsync(dialog.KeyName, dialog.KeyType);
                }
                catch (Exception ex)
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    EditStatusText.Text = $"Failed: {ex.Message}";
                }
            }).FileAndForget("RushdownRedis/NewKey");
        }

        private async Task StartNewKeyAsync(string key, string typeName)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_redis == null || !_redis.IsConnected)
            {
                EditStatusText.Text = "Not connected.";
                return;
            }

            var db = _redis.GetDatabase();
            if (await db.KeyExistsAsync(key))
            {
                await ShowValueAsync(key);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                EditStatusText.Text = "Key already exists — opened for editing.";
                return;
            }

            var type = typeName switch
            {
                "Hash" => RedisType.Hash,
                "List" => RedisType.List,
                "Set" => RedisType.Set,
                "Sorted Set" => RedisType.SortedSet,
                _ => RedisType.String,
            };

            _currentKey = key;
            _currentType = type;
            _isNewUnsavedKey = true;
            EditStatusText.Text = "New key — not saved yet. Add a value and click Save.";

            switch (type)
            {
                case RedisType.String:
                    KeyInfoText.Text = $"{key}  ·  String  ·  new (unsaved)";
                    ShowText(string.Empty);
                    break;

                case RedisType.Hash:
                    KeyInfoText.Text = $"{key}  ·  Hash  ·  new (unsaved)";
                    _hashRows.Clear();
                    _originalHashFields = new List<string>();
                    ShowGrid(_hashRows, readOnly: false,
                        ("Field", nameof(HashRow.Field), false, new DataGridLength(1, DataGridLengthUnitType.Star)),
                        ("Value", nameof(HashRow.Value), false, new DataGridLength(2, DataGridLengthUnitType.Star)));
                    break;

                case RedisType.List:
                    KeyInfoText.Text = $"{key}  ·  List  ·  new (unsaved)";
                    _listRows.Clear();
                    ShowGrid(_listRows, readOnly: false,
                        ("#", nameof(ListRow.Index), true, DataGridLength.Auto),
                        ("Value", nameof(ListRow.Value), false, new DataGridLength(1, DataGridLengthUnitType.Star)));
                    break;

                case RedisType.Set:
                    KeyInfoText.Text = $"{key}  ·  Set  ·  new (unsaved)";
                    _setRows.Clear();
                    ShowGrid(_setRows, readOnly: false,
                        ("Member", nameof(SetRow.Value), false, new DataGridLength(1, DataGridLengthUnitType.Star)));
                    break;

                case RedisType.SortedSet:
                    KeyInfoText.Text = $"{key}  ·  SortedSet  ·  new (unsaved)";
                    _zsetRows.Clear();
                    ShowGrid(_zsetRows, readOnly: false,
                        ("Score", nameof(ZSetRow.Score), false, DataGridLength.Auto),
                        ("Member", nameof(ZSetRow.Member), false, new DataGridLength(1, DataGridLengthUnitType.Star)));
                    break;
            }

            // Nothing persisted yet, so there's nothing to revert to, delete, or set a TTL on.
            RevertButton.IsEnabled = false;
            DeleteButton.IsEnabled = false;
            SetTtlButton.IsEnabled = false;
            PersistButton.IsEnabled = false;
            TtlSummaryText.Text = "No expiry (unsaved)";
            TtlText.Text = string.Empty;
        }

        private void DisconnectButton_Click(object sender, RoutedEventArgs e)
        {
            _redis?.Dispose();
            _redis = null;

            StatusText.Text = "Disconnected.";
            StatusDot.Fill = Brushes.Gray;
            ConnectButton.Content = "Connect";
            DisconnectButton.IsEnabled = false;

            SetDisconnectedState();
        }
        private async Task LoadKeysAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_redis == null || !_redis.IsConnected)
            {
                KeyCountText.Text = "Not connected.";
                return;
            }

            KeyCountText.Text = "Loading keys...";
            RefreshButton.IsEnabled = false;
            KeyTree.Items.Clear();

            var redis = _redis;
            var dbIndex = _selectedDb;

            var keys = await Task.Run(() =>
            {
                var endpoint = redis.GetEndPoints()[0];
                var server = redis.GetServer(endpoint);
                return server.Keys(database: dbIndex, pattern: "*", pageSize: 500)
                             .Take(5000)
                             .Select(k => (string)k)
                             .ToList();
            }).ConfigureAwait(true);

            var root = new KeyNode { Name = "" };
            foreach (var key in keys)
            {
                var parts = key.Split(':');
                var node = root;
                for (int i = 0; i < parts.Length; i++)
                {
                    var isLast = i == parts.Length - 1;
                    if (!node.Children.TryGetValue(parts[i], out var child))
                    {
                        child = new KeyNode { Name = parts[i] };
                        node.Children[parts[i]] = child;
                    }
                    if (isLast) child.FullKey = key;
                    node = child;
                }
            }

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            foreach (var child in root.Children.Values.OrderBy(c => c.Name))
                KeyTree.Items.Add(BuildTreeViewItem(child));

            KeyCountText.Text = keys.Count >= 5000
                ? $"{keys.Count} keys (capped)"
                : $"{keys.Count} keys";
            RefreshButton.IsEnabled = true;
        }

        private TreeViewItem BuildTreeViewItem(KeyNode node)
        {
            var item = new TreeViewItem
            {
                Header = node.IsLeaf && !node.Children.Any()
                    ? node.Name
                    : $"{node.Name} ({CountLeaves(node)})",
                Tag = node
            };

            foreach (var child in node.Children.Values
                         .OrderBy(c => !c.Children.Any())
                         .ThenBy(c => c.Name))
            {
                item.Items.Add(BuildTreeViewItem(child));
            }

            return item;
        }

        private int CountLeaves(KeyNode node) =>
            (node.IsLeaf ? 1 : 0) + node.Children.Values.Sum(CountLeaves);

        #endregion

        #region Value display

        private void KeyTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (!((e.NewValue as TreeViewItem)?.Tag is KeyNode node) || !node.IsLeaf)
                return;

            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    await ShowValueAsync(node.FullKey);
                }
                catch (Exception ex)
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    ShowMessage(ex.ToString());
                }
            }).FileAndForget("RushdownRedis/ShowValue");
        }

        private async Task ShowValueAsync(string key)
        {
            if (_redis == null || !_redis.IsConnected) return;

            var db = _redis.GetDatabase();
            var type = await db.KeyTypeAsync(key);
            var ttl = await db.KeyTimeToLiveAsync(key);

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            _currentKey = key;
            _currentType = type;
            _isNewUnsavedKey = false;
            EditStatusText.Text = string.Empty;
            UpdateTtlDisplay(ttl);

            switch (type)
            {
                case RedisType.String:
                    {
                        string raw = await db.StringGetAsync(key);
                        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                        KeyInfoText.Text = $"{key}  ·  String";
                        ShowText(TryPrettyJson(raw));
                        break;
                    }

                case RedisType.Hash:
                    {
                        var hash = await db.HashGetAllAsync(key);
                        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                        KeyInfoText.Text = $"{key}  ·  Hash  ·  {hash.Length} fields";

                        _hashRows.Clear();
                        foreach (var h in hash.OrderBy(x => (string)x.Name))
                            _hashRows.Add(new HashRow { Field = h.Name, Value = h.Value });
                        _originalHashFields = hash.Select(h => (string)h.Name).ToList();

                        ShowGrid(_hashRows, readOnly: false,
                            ("Field", nameof(HashRow.Field), false, new DataGridLength(1, DataGridLengthUnitType.Star)),
                            ("Value", nameof(HashRow.Value), false, new DataGridLength(2, DataGridLengthUnitType.Star)));
                        break;
                    }

                case RedisType.List:
                    {
                        var length = await db.ListLengthAsync(key);
                        var vals = await db.ListRangeAsync(key, 0, MaxEditableElements - 1);
                        var truncated = length > vals.Length;

                        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                        KeyInfoText.Text = $"{key}  ·  List  ·  {length} items";

                        _listRows.Clear();
                        for (int i = 0; i < vals.Length; i++)
                            _listRows.Add(new ListRow { Index = i.ToString(), Value = TryPrettyJson(vals[i]) });

                        ShowGrid(_listRows, readOnly: truncated,
                            ("#", nameof(ListRow.Index), true, DataGridLength.Auto),
                            ("Value", nameof(ListRow.Value), false, new DataGridLength(1, DataGridLengthUnitType.Star)));

                        if (truncated)
                            EditStatusText.Text = $"Showing first {MaxEditableElements} — too large to edit safely.";
                        break;
                    }

                case RedisType.Set:
                    {
                        var length = await db.SetLengthAsync(key);
                        var truncated = length > MaxEditableElements;
                        RedisValue[] vals;
                        if (truncated)
                        {
                            var redis = _redis;
                            vals = await Task.Run(() =>
                                redis.GetDatabase().SetScan(key, pageSize: 500)
                                     .Take(MaxEditableElements).ToArray()).ConfigureAwait(true);
                        }
                        else
                        {
                            vals = await db.SetMembersAsync(key);
                        }

                        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                        KeyInfoText.Text = $"{key}  ·  Set  ·  {length} members";

                        _setRows.Clear();
                        foreach (var v in vals.OrderBy(x => (string)x))
                            _setRows.Add(new SetRow { Value = v });

                        ShowGrid(_setRows, readOnly: truncated,
                            ("Member", nameof(SetRow.Value), false, new DataGridLength(1, DataGridLengthUnitType.Star)));

                        if (truncated)
                            EditStatusText.Text = $"Showing first {MaxEditableElements} — too large to edit safely.";
                        break;
                    }

                case RedisType.SortedSet:
                    {
                        var length = await db.SortedSetLengthAsync(key);
                        var vals = await db.SortedSetRangeByRankWithScoresAsync(key, 0, MaxEditableElements - 1);
                        var truncated = length > vals.Length;

                        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                        KeyInfoText.Text = $"{key}  ·  SortedSet  ·  {length} members";

                        _zsetRows.Clear();
                        foreach (var z in vals)
                            _zsetRows.Add(new ZSetRow
                            {
                                Score = z.Score.ToString(CultureInfo.InvariantCulture),
                                Member = z.Element
                            });

                        ShowGrid(_zsetRows, readOnly: truncated,
                            ("Score", nameof(ZSetRow.Score), false, DataGridLength.Auto),
                            ("Member", nameof(ZSetRow.Member), false, new DataGridLength(1, DataGridLengthUnitType.Star)));

                        if (truncated)
                            EditStatusText.Text = $"Showing first {MaxEditableElements} — too large to edit safely.";
                        break;
                    }

                case RedisType.None:
                    KeyInfoText.Text = key;
                    ShowMessage("(key no longer exists)");
                    break;

                default:
                    KeyInfoText.Text = $"{key}  ·  {type}";
                    ShowMessage($"(type {type} not supported yet)");
                    break;
            }
        }

        private void ShowText(string text)
        {
            ValueGrid.Visibility = Visibility.Collapsed;
            ValueGrid.ItemsSource = null;
            ValueText.Visibility = Visibility.Visible;
            ValueText.IsReadOnly = false;
            ValueText.Text = text ?? string.Empty;
            SaveButton.IsEnabled = true;
            RevertButton.IsEnabled = true;
            DeleteButton.IsEnabled = true;
            SetTtlButton.IsEnabled = true;
            PersistButton.IsEnabled = true;
        }

        private void ShowMessage(string text)
        {
            ValueGrid.Visibility = Visibility.Collapsed;
            ValueGrid.ItemsSource = null;
            ValueText.Visibility = Visibility.Visible;
            ValueText.IsReadOnly = true;
            ValueText.Text = text ?? string.Empty;
            SaveButton.IsEnabled = false;
            RevertButton.IsEnabled = _currentKey != null;
            DeleteButton.IsEnabled = _currentKey != null;
            SetTtlButton.IsEnabled = _currentKey != null;
            PersistButton.IsEnabled = _currentKey != null;
        }

        private void ShowGrid(object itemsSource, bool readOnly,
            params (string Header, string Path, bool ColumnReadOnly, DataGridLength Width)[] columns)
        {
            ValueText.Visibility = Visibility.Collapsed;
            ValueGrid.Visibility = Visibility.Visible;

            ValueGrid.ItemsSource = null;
            ValueGrid.Columns.Clear();
            foreach (var c in columns)
            {
                ValueGrid.Columns.Add(new DataGridTextColumn
                {
                    Header = c.Header,
                    Binding = new Binding(c.Path),
                    IsReadOnly = c.ColumnReadOnly,
                    Width = c.Width
                });
            }

            ValueGrid.IsReadOnly = readOnly;
            ValueGrid.CanUserAddRows = !readOnly;
            ValueGrid.CanUserDeleteRows = !readOnly;
            ValueGrid.ItemsSource = (System.Collections.IEnumerable?)itemsSource;

            SaveButton.IsEnabled = !readOnly;
            RevertButton.IsEnabled = true;
            DeleteButton.IsEnabled = true;
            SetTtlButton.IsEnabled = true;
            PersistButton.IsEnabled = true;
        }

        private void HideEditors()
        {
            ValueText.Visibility = Visibility.Collapsed;
            ValueGrid.Visibility = Visibility.Collapsed;
            ValueGrid.ItemsSource = null;
            EditStatusText.Text = string.Empty;
            SaveButton.IsEnabled = false;
            RevertButton.IsEnabled = false;
            DeleteButton.IsEnabled = false;
            SetTtlButton.IsEnabled = false;
            PersistButton.IsEnabled = false;
            TtlSummaryText.Text = string.Empty;
            TtlText.Text = string.Empty;
            _currentKey = null;
            _isNewUnsavedKey = false;
        }

        private void UpdateTtlDisplay(TimeSpan? ttl)
        {
            TtlSummaryText.Text = ttl.HasValue
                ? $"Expires in {ttl.Value:hh\\:mm\\:ss}"
                : "No expiry";
            TtlText.Text = string.Empty;
        }

        private static string TryPrettyJson(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return raw;
            var trimmed = raw.TrimStart();
            if (trimmed.Length == 0 || (trimmed[0] != '{' && trimmed[0] != '[')) return raw;

            try
            {
                return JToken.Parse(raw).ToString(Formatting.Indented);
            }
            catch (JsonException)
            {
                return raw;
            }
        }

        #endregion

        #region Save / Revert

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    await SaveAsync();
                }
                catch (Exception ex)
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    EditStatusText.Text = $"Save failed: {ex.Message}";
                }
            }).FileAndForget("RushdownRedis/Save");
        }

        private void RevertButton_Click(object sender, RoutedEventArgs e)
        {
            var key = _currentKey;
            if (key == null) return;

            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    await ShowValueAsync(key);
                }
                catch (Exception ex)
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    EditStatusText.Text = $"Reload failed: {ex.Message}";
                }
            }).FileAndForget("RushdownRedis/Revert");
        }

        private void DeleteButton_Click(object sender, RoutedEventArgs e)
        {
            var key = _currentKey;
            if (key == null) return;

            var result = MessageBox.Show(
                $"Delete key \"{key}\"? This cannot be undone.",
                "Delete Key",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);

            if (result != MessageBoxResult.Yes) return;

            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    await DeleteAsync(key);
                }
                catch (Exception ex)
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    EditStatusText.Text = $"Delete failed: {ex.Message}";
                }
            }).FileAndForget("RushdownRedis/Delete");
        }

        private async Task DeleteAsync(string key)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_redis == null || !_redis.IsConnected)
            {
                EditStatusText.Text = "Not connected.";
                return;
            }

            var db = _redis.GetDatabase();
            await db.KeyDeleteAsync(key);

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            HideEditors();
            KeyInfoText.Text = string.Empty;
            await LoadKeysAsync();
        }

        private void SetTtlButton_Click(object sender, RoutedEventArgs e)
        {
            var key = _currentKey;
            if (key == null) return;

            var text = TtlText.Text.Trim();
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) || seconds <= 0)
            {
                EditStatusText.Text = "Enter a positive number of seconds for the TTL.";
                return;
            }

            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    await ApplyTtlAsync(key, TimeSpan.FromSeconds(seconds));
                }
                catch (Exception ex)
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    EditStatusText.Text = $"Set TTL failed: {ex.Message}";
                }
            }).FileAndForget("RushdownRedis/SetTtl");
        }

        private void PersistButton_Click(object sender, RoutedEventArgs e)
        {
            var key = _currentKey;
            if (key == null) return;

            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    await ApplyTtlAsync(key, null);
                }
                catch (Exception ex)
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    EditStatusText.Text = $"Persist failed: {ex.Message}";
                }
            }).FileAndForget("RushdownRedis/Persist");
        }

        private async Task ApplyTtlAsync(string key, TimeSpan? ttl)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_redis == null || !_redis.IsConnected)
            {
                EditStatusText.Text = "Not connected.";
                return;
            }

            var db = _redis.GetDatabase();
            var applied = ttl.HasValue
                ? await db.KeyExpireAsync(key, ttl.Value)
                : await db.KeyPersistAsync(key);

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (!applied)
            {
                EditStatusText.Text = ttl.HasValue ? "Key no longer exists." : "No expiry to remove.";
                return;
            }

            UpdateTtlDisplay(ttl);
            EditStatusText.Text = ttl.HasValue
                ? $"TTL set to {ttl.Value.TotalSeconds:0}s."
                : "Expiry removed.";
        }

        private async Task SaveAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_currentKey == null || _redis == null || !_redis.IsConnected)
            {
                EditStatusText.Text = "Not connected.";
                return;
            }

            // Flush any in-progress cell edit into the bound row objects
            ValueGrid.CommitEdit(DataGridEditingUnit.Row, true);

            var db = _redis.GetDatabase();
            var key = _currentKey;

            switch (_currentType)
            {
                case RedisType.String:
                    await db.StringSetAsync(key, ValueText.Text, keepTtl: true);
                    break;

                case RedisType.Hash:
                    {
                        var rows = _hashRows.Where(r => !string.IsNullOrEmpty(r.Field)).ToList();
                        var dupe = rows.GroupBy(r => r.Field).FirstOrDefault(g => g.Count() > 1);
                        if (dupe != null)
                        {
                            EditStatusText.Text = $"Duplicate field '{dupe.Key}' — fields must be unique.";
                            return;
                        }

                        var entries = rows.Select(r => new HashEntry(r.Field, r.Value ?? "")).ToArray();
                        var removed = _originalHashFields
                            .Except(rows.Select(r => r.Field))
                            .Select(f => (RedisValue)f)
                            .ToArray();

                        var tran = db.CreateTransaction();
                        if (entries.Length > 0) _ = tran.HashSetAsync(key, entries);
                        if (removed.Length > 0) _ = tran.HashDeleteAsync(key, removed);
                        await tran.ExecuteAsync();
                        break;
                    }

                case RedisType.List:
                    {
                        var values = _listRows
                            .Where(r => r.Value != null)
                            .Select(r => (RedisValue)MinifyIfJson(r.Value))
                            .ToArray();
                        await RewriteKeyAsync(db, key, tran =>
                        {
                            if (values.Length > 0) _ = tran.ListRightPushAsync(key, values);
                        });
                        break;
                    }

                case RedisType.Set:
                    {
                        var values = _setRows
                            .Where(r => !string.IsNullOrEmpty(r.Value))
                            .Select(r => (RedisValue)r.Value)
                            .Distinct()
                            .ToArray();
                        await RewriteKeyAsync(db, key, tran =>
                        {
                            if (values.Length > 0) _ = tran.SetAddAsync(key, values);
                        });
                        break;
                    }

                case RedisType.SortedSet:
                    {
                        var entries = new List<SortedSetEntry>();
                        foreach (var r in _zsetRows.Where(r => !string.IsNullOrEmpty(r.Member)))
                        {
                            if (!double.TryParse(r.Score, NumberStyles.Float, CultureInfo.InvariantCulture, out var score))
                            {
                                EditStatusText.Text = $"Invalid score '{r.Score}' for member '{r.Member}'.";
                                return;
                            }
                            entries.Add(new SortedSetEntry(r.Member, score));
                        }
                        var arr = entries.ToArray();
                        await RewriteKeyAsync(db, key, tran =>
                        {
                            if (arr.Length > 0) _ = tran.SortedSetAddAsync(key, arr);
                        });
                        break;
                    }

                default:
                    EditStatusText.Text = $"Saving type {_currentType} is not supported.";
                    return;
            }

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            EditStatusText.Text = $"Saved {DateTime.Now:HH:mm:ss}";

            if (_isNewUnsavedKey)
                await LoadKeysAsync();

            await ShowValueAsync(key);
        }

        /// <summary>
        /// Atomically replaces a collection key's contents (DEL + re-add) while
        /// preserving its TTL. Redis has no in-place "replace all" for lists/sets.
        /// </summary>
        private static async Task RewriteKeyAsync(IDatabase db, string key, Action<ITransaction> addBack)
        {
            var ttl = await db.KeyTimeToLiveAsync(key);
            var tran = db.CreateTransaction();
            _ = tran.KeyDeleteAsync(key);
            addBack(tran);
            if (ttl.HasValue) _ = tran.KeyExpireAsync(key, ttl);
            await tran.ExecuteAsync();
        }

        /// <summary>
        /// List values are pretty-printed for display; minify back on save so
        /// stored payloads stay compact (round-trips to the same JSON).
        /// </summary>
        private static string MinifyIfJson(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return value;
            var trimmed = value.TrimStart();
            if (trimmed.Length == 0 || (trimmed[0] != '{' && trimmed[0] != '[')) return value;

            try
            {
                return JToken.Parse(value).ToString(Formatting.None);
            }
            catch (JsonException)
            {
                return value;
            }
        }

        #endregion
    }

    public class KeyNode
    {
        public string Name { get; set; }
        public string FullKey { get; set; }
        public bool IsLeaf => FullKey != null;
        public Dictionary<string, KeyNode> Children { get; } = new Dictionary<string, KeyNode>();
    }

    public class HashRow
    {
        public string Field { get; set; }
        public string Value { get; set; }
    }

    public class ListRow
    {
        public string Index { get; set; }
        public string Value { get; set; }
    }

    public class SetRow
    {
        public string Value { get; set; }
    }

    public class ZSetRow
    {
        public string Score { get; set; }
        public string Member { get; set; }
    }
}