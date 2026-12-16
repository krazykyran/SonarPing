using Microsoft.UI.Xaml;
using SonarPing.ViewModels;

namespace SonarPing;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon("Assets/AppIcon.ico");
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1100, 800));
    }

    public void NavigateToMain(MainViewModel viewModel)
    {
        RootFrame.Navigate(typeof(MainPage), viewModel);
    }
}
