namespace Sentry.Samples.Maui.MacOS;

public class App : Application
{
    protected override Window CreateWindow(IActivationState? activationState) =>
        new(new NavigationPage(new MainPage())) { Title = "Sentry MAUI on macOS" };
}
