using System.Windows;
using LiveSubs.App.Services;

namespace LiveSubs.App;

/// <summary>A question before something that cannot be undone. Enter and Esc both mean no.</summary>
public partial class AskWindow : Window
{
    private AskWindow()
    {
        ThemeMode = Theme.Mode;
        InitializeComponent();
    }

    public static bool Ask(Window owner, string question, string details, string yes)
    {
        var window = new AskWindow { Owner = owner };
        window.Question.Text = question;
        window.Details.Text = details;
        window.Yes.Content = yes;
        return window.ShowDialog() == true;
    }

    private void Yes_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
