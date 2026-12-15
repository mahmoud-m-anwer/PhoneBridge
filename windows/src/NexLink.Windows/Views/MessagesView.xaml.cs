using System.Windows.Input;
using NexLink.Windows.ViewModels;

namespace NexLink.Windows.Views;

public partial class MessagesView : System.Windows.Controls.UserControl
{
    public MessagesView()
    {
        InitializeComponent();
    }

    private void Composer_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None &&
            DataContext is MessagesAndContactsViewModel vm)
        {
            vm.SendSmsCommand.Execute(null);
            e.Handled = true;
        }
    }
}
