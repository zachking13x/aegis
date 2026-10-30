using Aegis.Core.Tools;

namespace Aegis.Tests;

/// <summary>
/// "Launch the one pinned to the taskbar": the Favorites-blob parser must pull the version-less family name
/// (never the stale versioned full name, never a different app), and the manifest supplies the app id.
/// </summary>
public class TaskbarPinsTests
{
    // Shape of the real decoded Taskband blob (2026-10-12): binary noise around a family name AND a
    // versioned full name, plus other pinned packages.
    private const string Blob =
        "\u0001\u0008&Windows PowerShell.lnk\u0000\u0026590453723.StreamCommand_gpwryr45emrqa\u0000\u0027" +
        "\u0008590453723.StreamCommand_1.0.28.0_neutral__gpwryr45emrqa\u0000y" +
        @"C:\Program Files\WindowsApps\590453723.StreamCommand_1.0.28.0_neutral__gpwryr45emrqa" + "\u0000" +
        "590453723.CleanAimTracker_gpwryr45emrqa!App\u0000Microsoft.WindowsStore_8wekyb3d8bbwe!App";

    [Fact]
    public void Finds_only_the_family_name_of_the_matching_app() =>
        Assert.Equal(["590453723.StreamCommand_gpwryr45emrqa"],
            TaskbarPins.FamilyNames(Blob, TaskbarPins.Squash("Stream Command")).ToList());

    [Fact]
    public void A_differently_named_dev_build_pin_is_followed()
    {
        var blob = "\u0000590453723.StreamCommandDev_abcdefghij123\u0000";
        Assert.Equal(["590453723.StreamCommandDev_abcdefghij123"],
            TaskbarPins.FamilyNames(blob, "streamcommand").ToList());
    }

    [Fact]
    public void Unpinned_app_yields_nothing() =>
        Assert.Empty(TaskbarPins.FamilyNames(Blob, "focuslens"));

    [Fact]
    public void Manifest_app_id_is_read()
    {
        const string xml = """
            <Package><Identity Name="590453723.StreamCommand" Version="1.0.29.0" />
            <Applications>
              <Application Id="StreamCommand" Executable="StreamCommand.exe" EntryPoint="Windows.FullTrustApplication">
            </Applications></Package>
            """;
        Assert.Equal("StreamCommand", TaskbarPins.ManifestAppId(xml));
        Assert.Null(TaskbarPins.ManifestAppId("<Package />"));
    }
}
