using System.Windows;
using LocalApiProxy.App.ViewModels;
using LocalApiProxy.Core;

namespace LocalApiProxy.App;

public partial class ProfileEditorWindow : Window
{
    public ProfileEditorWindow(ProfileEditorViewModel model)
    {
        InitializeComponent();
        DataContext = model;
    }

    public ProxyProfile? Result { get; private set; }

    private void SaveClick(object sender, RoutedEventArgs e)
    {
        Result = ((ProfileEditorViewModel)DataContext).Validate();
        if (Result is not null) DialogResult = true;
    }
}
