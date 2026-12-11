namespace Sentry.Samples.Tvos;

public class MainViewController : UIViewController
{
    public override void ViewDidLoad()
    {
        base.ViewDidLoad();

        var label = new UILabel
        {
            TextAlignment = UITextAlignment.Center,
            Text = "Hello, tvOS!"
        };

        // A managed exception that we catch and handle (won't crash the app)
        var managedCrashButton = CreateButton("Managed Crash", () =>
        {
            try
            {
                throw new Exception("Catch this!");
            }
            catch (Exception e)
            {
                SentrySdk.CaptureException(e);
            }
        });

        // An unhandled managed exception. It crashes the app before Sentry can send the event, but the
        // caching transport writes it to disk and sends it the next time the app is launched.
        var unhandledCrashButton = CreateButton("Unhandled Crash", () =>
        {
            string s = null!;
            Console.WriteLine("Length: {0}", s.Length);
        });

        // A native crash. The Cocoa SDK captures it and sends it the next time the app is launched.
        var nativeCrashButton = CreateButton("Native Crash", () =>
        {
#pragma warning disable CS0618 // Type or member is obsolete
            SentrySdk.CauseCrash(CrashType.Native);
#pragma warning restore CS0618 // Type or member is obsolete
        });

        var stackView = new UIStackView([label, managedCrashButton, unhandledCrashButton, nativeCrashButton])
        {
            Axis = UILayoutConstraintAxis.Vertical,
            Distribution = UIStackViewDistribution.FillEqually,
            Alignment = UIStackViewAlignment.Center,
            Spacing = 40,
            TranslatesAutoresizingMaskIntoConstraints = false,
        };

        View!.AddSubview(stackView);
        NSLayoutConstraint.ActivateConstraints([
            stackView.CenterXAnchor.ConstraintEqualTo(View.CenterXAnchor),
            stackView.CenterYAnchor.ConstraintEqualTo(View.CenterYAnchor),
            stackView.WidthAnchor.ConstraintEqualTo(View.WidthAnchor, 0.6f),
            stackView.HeightAnchor.ConstraintEqualTo(View.HeightAnchor, 0.5f)
        ]);
    }

    // On tvOS buttons are activated with the Siri Remote, which raises PrimaryActionTriggered
    private static UIButton CreateButton(string title, Action action)
    {
        var button = new UIButton(UIButtonType.System);
        button.SetTitle(title, UIControlState.Normal);
        button.PrimaryActionTriggered += (_, _) =>
        {
            Console.WriteLine($"{title} button clicked!");
            action();
        };
        return button;
    }
}
