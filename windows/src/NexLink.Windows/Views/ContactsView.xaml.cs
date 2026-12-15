using System.Windows;
using NexLink.Core.Models;
using NexLink.Windows.ViewModels;

namespace NexLink.Windows.Views;

public partial class ContactsView : System.Windows.Controls.UserControl
{
    public ContactsView()
    {
        InitializeComponent();
    }

    private void CallContact_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ContactItem c } &&
            c.PhoneNumbers.FirstOrDefault() is { } phone &&
            DataContext is MainShellViewModel shell)
        {
            shell.CallsVm.PlaceOutgoingCallCommand.Execute(phone);
            shell.Navigate("Calls");
        }
    }

    private void MessageContact_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ContactItem c } &&
            c.PhoneNumbers.FirstOrDefault() is { } phone &&
            DataContext is MainShellViewModel shell)
        {
            shell.MessagesVm.StartNewConversationCommand.Execute(phone);
            shell.Navigate("Messages");
        }
    }
}
