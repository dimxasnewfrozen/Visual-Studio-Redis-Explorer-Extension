using Microsoft.VisualStudio.PlatformUI;
using System.Windows;
using System.Windows.Controls;

namespace RedisExplorer
{
    public partial class NewKeyDialog : DialogWindow
    {
        public string KeyName { get; private set; }
        public string KeyType { get; private set; }

        public NewKeyDialog()
        {
            InitializeComponent();
            KeyNameTextBox.Focus();
        }

        private void OkButton_Click(object sender, RoutedEventArgs e)
        {
            var name = KeyNameTextBox.Text.Trim();
            if (string.IsNullOrEmpty(name))
            {
                ErrorText.Text = "Key name is required.";
                return;
            }

            KeyName = name;
            KeyType = ((ComboBoxItem)TypeComboBox.SelectedItem).Content.ToString();
            DialogResult = true;
        }
    }
}
