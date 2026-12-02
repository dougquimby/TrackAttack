using System.Reflection;
using System.Windows.Controls;

namespace TrackAttack.Views;

/// <summary>Displays guides to Track Attack's features.</summary>
public partial class HelpView : UserControl
{
    /// <summary>Creates the help view.</summary>
    public HelpView()
    {
        InitializeComponent();
        var assembly = typeof(HelpView).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? throw new InvalidOperationException("The application version is missing.");
        var buildDate = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "BuildDateUtc").Value
            ?? throw new InvalidOperationException("The application build date is missing.");
        BuildInfoText.Text = $"Version {version} · Built {buildDate} (UTC)";
    }
}
