using System.Windows;
using System.Windows.Input;

namespace CornerCalendar.Views;

public partial class UpdatePromptWindow : Window
{
    public UpdatePromptWindow(string title, string message, bool canOpenRelease = false)
    {
        InitializeComponent();
        Title = title;
        PromptTitleText.Text = title;
        PromptMessageText.Text = message;
        CancelButton.Visibility = canOpenRelease ? Visibility.Visible : Visibility.Collapsed;
        ConfirmButton.Content = canOpenRelease ? "打开下载页面" : "知道了";
        ConfirmButton.IsCancel = !canOpenRelease;
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OnTitleMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        DragMove();
    }
}
