using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ACL;

public partial class WelcomeWindow : Window
{
    /// <summary>"offline" / "microsoft" / "authlib" / "".</summary>
    public string AccountDialog { get; private set; } = "";
    /// <summary>Page to open after the wizard, e.g. "download".</summary>
    public string RedirectPage { get; private set; } = "";

    public WelcomeWindow()
    {
        InitializeComponent();
        Opacity = 0;
        Loaded += (_, _) => BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    private void ShowStep(FrameworkElement step)
    {
        foreach (FrameworkElement s in new FrameworkElement[] { StepWelcome, StepAccount, StepGame })
            s.Visibility = s == step ? Visibility.Visible : Visibility.Collapsed;
        if (step.RenderTransform is not TranslateTransform t)
        {
            t = new TranslateTransform();
            step.RenderTransform = t;
        }
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        step.Opacity = 0;
        step.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease });
        t.X = 24;
        t.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(24, 0, TimeSpan.FromMilliseconds(280)) { EasingFunction = ease });
    }

    private void Start_Click(object sender, RoutedEventArgs e) => ShowStep(StepAccount);
    private void Back_Click(object sender, RoutedEventArgs e) => ShowStep(StepWelcome);

    private void AccountNext_Click(object sender, RoutedEventArgs e)
    {
        AccountDialog = WelcomeMicrosoft.IsChecked == true ? "microsoft"
            : WelcomeAuthlib.IsChecked == true ? "authlib"
            : "offline";
        ShowStep(StepGame);
    }

    private void GoDownload_Click(object sender, RoutedEventArgs e)
    {
        RedirectPage = "download";
        DialogResult = true;
    }

    private void SkipGame_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    private void Close_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
