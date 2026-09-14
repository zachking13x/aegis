using Aegis.Core.Tools;

namespace Aegis.Tests;

public class BrowserResolutionTests
{
    [Theory]
    [InlineData("browser")]
    [InlineData("a browser")]
    [InlineData("web browser")]
    [InlineData("a web browser")]
    [InlineData("internet browser")]
    [InlineData("my browser")]
    [InlineData("open a browser")]   // the router passes the whole tail through
    [InlineData("browser tab")]
    [InlineData("a tab")]
    [InlineData("new tab")]
    [InlineData("tab")]
    public void Generic_browser_terms_are_recognized(string q) => Assert.True(AppResolver.IsBrowserRequest(q));

    [Theory]
    [InlineData("chrome")]
    [InlineData("google chrome")]
    [InlineData("edge")]
    [InlineData("spotify")]
    [InlineData("notepad")]
    [InlineData("file explorer")]
    public void Named_apps_are_not_browser_requests(string q) => Assert.False(AppResolver.IsBrowserRequest(q));

    [Theory]
    [InlineData("\"C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe\" --single-argument %1", "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe")]
    [InlineData("C:\\Windows\\System32\\msedge.exe %1", "C:\\Windows\\System32\\msedge.exe")]
    public void ExtractExe_pulls_the_path(string command, string expected)
        => Assert.Equal(expected, DefaultBrowser.ExtractExe(command));
}
