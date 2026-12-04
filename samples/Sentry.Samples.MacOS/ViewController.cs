using ObjCRuntime;

namespace Sentry.Samples.MacOS;

public partial class ViewController : NSViewController
{
    protected ViewController(NativeHandle handle) : base(handle)
    {
        // This constructor is required if the view controller is loaded from a xib or a storyboard.
        // Do not put any initialization here, use ViewDidLoad instead.
    }

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();

        // A managed exception that we catch and handle (won't crash the app)
        var managedCrashButton = NSButton.CreateButton("Managed Crash", () =>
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
        var unhandledCrashButton = NSButton.CreateButton("Unhandled Crash", () =>
        {
            string s = null!;
            Console.WriteLine("Length: {0}", s.Length);
        });

        // A native crash. The Cocoa SDK captures it and sends it the next time the app is launched.
        var nativeCrashButton = NSButton.CreateButton("Native Crash", () =>
        {
#pragma warning disable CS0618 // Type or member is obsolete
            SentrySdk.CauseCrash(CrashType.Native);
#pragma warning restore CS0618 // Type or member is obsolete
        });

        var stackView = NSStackView.FromViews([managedCrashButton, unhandledCrashButton, nativeCrashButton]);
        stackView.Orientation = NSUserInterfaceLayoutOrientation.Vertical;
        stackView.Spacing = 10;
        stackView.TranslatesAutoresizingMaskIntoConstraints = false;

        View.AddSubview(stackView);
        NSLayoutConstraint.ActivateConstraints([
            stackView.CenterXAnchor.ConstraintEqualTo(View.CenterXAnchor),
            stackView.CenterYAnchor.ConstraintEqualTo(View.CenterYAnchor)
        ]);
    }

    public override NSObject RepresentedObject
    {
        get => base.RepresentedObject;
        set
        {
            base.RepresentedObject = value;

            // Update the view, if already loaded.
        }
    }
}
