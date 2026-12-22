using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Path = Avalonia.Controls.Shapes.Path;
using Picvium.App.Platform;
using Picvium.App.Localization;

namespace Picvium.App;

internal sealed partial class ShortcutsWindow : Window
{
    /// <summary>Menu path of every command reachable from the menu bar (first occurrence wins).</summary>
    internal static Dictionary<string, string> MenuPaths(Menu menu, bool includeHidden = false)
        => ActionPaths(menu.Items.OfType<MenuItem>(), "", includeHidden).GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First().Path);

    private static IEnumerable<(string Id, string Path)> ActionPaths(IEnumerable<MenuItem> items, string parent, bool includeHidden)
    {
        foreach (var item in items.Where(item => includeHidden || item.IsVisible))
        {
            var name = MainWindow.CleanActionName(item.Header?.ToString() ?? "");
            var path = parent.Length == 0 ? name : $"{parent} > {name}";
            if (item.Tag is string id) yield return (id, path);
            foreach (var child in ActionPaths(item.Items.OfType<MenuItem>(), path, includeHidden)) yield return child;
        }
    }

}

/// <summary>help.about: product identity, version, homepage and developer support.</summary>
internal sealed class AboutWindow : Window
{
    public const string Homepage = "https://deuxdoom.github.io/PICVIUM/";
    private const string SupportUrl = "https://litt.ly/deuxdoom";

    public AboutWindow()
    {
        Name = "AboutWindow";
        Loc.Bind(this, TitleProperty, "about.title");
        Width = 520; MinWidth = 400;
        SizeToContent = SizeToContent.Height;
        CanResize = false; ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Bind(BackgroundProperty, this.GetResourceObservable("Background"));
        Bind(ForegroundProperty, this.GetResourceObservable("TextPrimary"));
        var assembly = typeof(AboutWindow).Assembly;
        var version = (assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString() ?? "?").Split('+')[0];
        Bitmap Asset(string name)
        {
            using var stream = AssetLoader.Open(new Uri("avares://Picvium/Assets/" + name));
            return new Bitmap(stream);
        }
        var logo = new Image { Name = "AboutLogo", Width = 96, Height = 96, Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center, Source = Asset("picvium-icon-256.png"), Margin = new Thickness(0, 0, 0, 16) };
        var wordmark = new Image { Name = "AboutWordmark", Width = 244, Height = 56, Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center, Source = Asset("picvium-wordmark-960.png") };
        var versionText = new TextBlock { Name = "AboutVersion", Text = L.F("about.version", version), FontSize = 12,
            FontWeight = FontWeight.Medium, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        var badge = new Border { CornerRadius = new CornerRadius(100), Padding = new Thickness(14, 6),
            Margin = new Thickness(0, 20, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Child = versionText };
        badge.Bind(Border.BackgroundProperty, this.GetResourceObservable("Background"));
        var slogan = Loc.Bind(new TextBlock { Name = "AboutSlogan", FontSize = 17, FontWeight = FontWeight.Medium,
            TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) }, TextBlock.TextProperty, "brand.slogan");
        var description = Loc.Bind(new TextBlock { Name = "AboutDescription", FontSize = 13, TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) }, TextBlock.TextProperty, "assoc.description");
        description.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextSecondary"));
        var card = new Border { Name = "AboutBrandCard", CornerRadius = new CornerRadius(18), Padding = new Thickness(32, 32, 32, 28),
            Child = new StackPanel { Children = { logo, wordmark, slogan, description, badge } } };
        card.Bind(Border.BackgroundProperty, this.GetResourceObservable("Surface"));
        var copyright = new TextBlock { Name = "AboutCopyright", FontSize = 11, TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 16, 0, 16),
            Text = assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? "" };
        copyright.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextSecondary"));
        var close = Loc.Bind(new Button { Name = "AboutClose", MinWidth = 88, IsDefault = true, IsCancel = true },
            ContentControl.ContentProperty, "common.close");
        close.Classes.Add("primary"); close.Click += (_, _) => Close();
        var homepage = Loc.Bind(new Button { Name = "AboutHomepage", MinWidth = 100 }, ContentControl.ContentProperty, "about.homepage");
        homepage.Click += (_, _) => _ = DesktopShell.OpenUri(this, new Uri(Homepage));
        var support = new Button
        {
            Name = "AboutSupport", MinWidth = 116, Padding = new Thickness(12, 3),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 6,
                Children =
                {
                    CoffeeIcon(),
                    Loc.Bind(new TextBlock { VerticalAlignment = VerticalAlignment.Center }, TextBlock.TextProperty, "about.support")
                }
            }
        };
        Loc.SetName(support, "about.support");
        Loc.SetTip(support, "about.supportTip");
        support.Click += (_, _) => _ = DesktopShell.OpenUri(this, new Uri(SupportUrl));
        Content = new StackPanel { Margin = new Thickness(24), Children = { card, copyright,
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center,
                Children = { homepage, support, close } } } };
        void LanguageChanged(object? sender, EventArgs e) => versionText.Text = L.F("about.version", version);
        Strings.Localizer.Changed += LanguageChanged;
        Closed += (_, _) =>
        {
            Strings.Localizer.Changed -= LanguageChanged;
            var logoBitmap = logo.Source as Bitmap; var wordmarkBitmap = wordmark.Source as Bitmap;
            logo.Source = wordmark.Source = null;
            logoBitmap?.Dispose(); wordmarkBitmap?.Dispose();
        };
    }

    private Panel CoffeeIcon()
    {
        var cup = new Path { Data = (Geometry?)this.FindResource("SupportCupGeometry"), StrokeThickness = 1.6 };
        cup.Bind(Path.FillProperty, this.GetResourceObservable("SupportIconFill"));
        cup.Bind(Path.StrokeProperty, this.GetResourceObservable("TextPrimary"));
        var details = new Path { Data = (Geometry?)this.FindResource("SupportOutlineGeometry"),
            StrokeThickness = 1.6, StrokeLineCap = PenLineCap.Round };
        details.Bind(Path.StrokeProperty, this.GetResourceObservable("TextPrimary"));
        var heart = new Path { Data = (Geometry?)this.FindResource("SupportHeartGeometry") };
        heart.Bind(Path.FillProperty, this.GetResourceObservable("SupportHeartFill"));
        return new Panel { Width = 24, Height = 24, IsHitTestVisible = false, Children = { cup, details, heart } };
    }
}
