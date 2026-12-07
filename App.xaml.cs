using System;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Graphics.Display;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace YouTubeTVWP
{
    /// <summary>
    /// Application entry point. Bootstraps the single fullscreen MainPage
    /// (which hosts the IE11 Trident WebView), locks the app to landscape,
    /// and hides the phone status bar for a borderless look.
    /// </summary>
    sealed partial class App : Application
    {
        public App()
        {
            InitializeComponent();
            Suspending += OnSuspending;
        }

        protected override async void OnLaunched(LaunchActivatedEventArgs e)
        {
            // YouTube TV is a landscape TV UI — lock the app to landscape.
            DisplayInformation.AutoRotationPreferences = DisplayOrientations.Landscape;

            Frame rootFrame = Window.Current.Content as Frame;
            if (rootFrame == null)
            {
                rootFrame = new Frame();
                Window.Current.Content = rootFrame;
            }

            if (rootFrame.Content == null)
            {
                // The MainPage constructor performs the first spoofed navigation.
                rootFrame.Navigate(typeof(MainPage), e.Arguments);
            }
            Window.Current.Activate();

            // Hide the phone status bar (clock / signal / battery) for a
            // true edge-to-edge fullscreen look.
            try
            {
                await StatusBar.GetForCurrentView().HideAsync();
            }
            catch
            {
                // StatusBar only exists on phone — non-fatal elsewhere.
            }
        }

        private void OnSuspending(object sender, SuspendingEventArgs e)
        {
            // Nothing to persist — the app always reloads YouTube TV fresh.
        }
    }
}
