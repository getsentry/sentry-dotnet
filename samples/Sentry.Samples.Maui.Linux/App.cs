namespace Sentry.Samples.Maui.Linux;

public class App : Application
{
    protected override Window CreateWindow(IActivationState? activationState) =>
        new(new NavigationPage(new MainPage())) { Title = "Sentry MAUI on Linux" };
}
