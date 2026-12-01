using NewDesk.Core;
using Xunit;

namespace NewDesk.Core.Tests;

public class LogonShellTests
{
    [Fact]
    public void Command_names_the_watchdog_quoted_with_its_flag()
    {
        var command = LogonShell.Command(@"C:\Tools\New Desk\NewDesk.Watchdog.exe");
        Assert.Equal("\"C:\\Tools\\New Desk\\NewDesk.Watchdog.exe\" --logon-shell", command);
        Assert.True(LogonShell.IsNewDesk(command));
        Assert.False(LogonShell.IsExplorer(command));
        Assert.Equal(@"C:\Tools\New Desk\NewDesk.Watchdog.exe", LogonShell.ProgramOf(command));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("explorer.exe")]
    [InlineData("Explorer.EXE")]
    [InlineData(@"C:\Windows\explorer.exe")]
    [InlineData("\"C:\\Windows\\explorer.exe\" /nouaccheck")]
    public void Explorer_or_nothing_means_Windows_shell(string? value)
    {
        Assert.True(LogonShell.IsExplorer(value));
        Assert.False(LogonShell.IsNewDesk(value));
    }

    [Fact]
    public void Another_shell_is_neither()
    {
        Assert.False(LogonShell.IsExplorer(@"C:\Cairo\CairoDesktop.exe"));
        Assert.False(LogonShell.IsNewDesk(@"C:\Cairo\CairoDesktop.exe"));
    }

    [Fact]
    public void Three_failed_starts_in_a_row_stop_NewDesk()
    {
        var failures = StartFailures.From(0);
        for (var i = 0; i < 3; i++)
        {
            Assert.True(failures.MayStart());
            failures.Failed();
        }
        Assert.False(failures.MayStart());
    }

    [Fact]
    public void A_good_start_clears_the_count()
    {
        var failures = StartFailures.From(2);
        failures.Succeeded();
        Assert.Equal(0, failures.InARow);
        Assert.True(failures.MayStart());
    }
}
