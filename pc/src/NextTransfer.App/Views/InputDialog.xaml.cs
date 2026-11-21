using System.IO;
using System.Windows;

namespace NextTransfer.App.Views;

public partial class InputDialog : Window
{
    public InputDialog(string title, string label, string initial, bool selectStem)
    {
        InitializeComponent();
        Title = title;
        Label.Text = label;
        Input.Text = initial;
        Loaded += (_, _) =>
        {
            Input.Focus();
            var stem = Path.GetFileNameWithoutExtension(initial);
            if (selectStem && stem.Length > 0)
                Input.Select(0, stem.Length);
            else
                Input.SelectAll();
        };
    }

    public string Value => Input.Text;

    private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
}
