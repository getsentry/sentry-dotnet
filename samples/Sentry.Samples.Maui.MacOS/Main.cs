using AppKit;
using Sentry.Samples.Maui.MacOS;

NSApplication.Init();
NSApplication.SharedApplication.Delegate = new MauiMacOSAppDelegate();
NSApplication.Main(args);
