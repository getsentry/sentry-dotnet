namespace Sentry.Samples.Maui.Linux;

public class MainPage : ContentPage
{
    public MainPage()
    {
        Title = "Sentry MAUI on Linux";
        Content = new VerticalStackLayout
        {
            Spacing = 20,
            Padding = new Thickness(30, 0),
            VerticalOptions = LayoutOptions.Center,
            Children =
            {
                new Label { Text = "Hello, Linux!", FontSize = 32, HorizontalOptions = LayoutOptions.Center },
                CreateButton("Navigate", async () => await Navigation.PushAsync(new ContentPage
                {
                    Title = "Second page",
                    Content = new Label { Text = "Go back to see the navigation breadcrumbs", VerticalOptions = LayoutOptions.Center, HorizontalOptions = LayoutOptions.Center }
                })),
                // A managed exception that we catch and handle (won't crash the app)
                CreateButton("Managed Crash", () =>
                {
                    try
                    {
                        throw new Exception("Catch this!");
                    }
                    catch (Exception e)
                    {
                        SentrySdk.CaptureException(e);
                    }
                }),
                // An unhandled managed exception. It crashes the app before Sentry can send the event, but the
                // caching transport writes it to disk and sends it the next time the app is launched.
                CreateButton("Unhandled Crash", () => throw new InvalidOperationException("Unhandled exception from the MAUI Linux sample"))
            }
        };
    }

    private static Button CreateButton(string text, Action onClicked)
    {
        var button = new Button { Text = text, HorizontalOptions = LayoutOptions.Center };
        button.Clicked += (_, _) => onClicked();
        return button;
    }
}
