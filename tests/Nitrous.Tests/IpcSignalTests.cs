using System;
using System.Threading;
using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public class IpcSignalTests : IDisposable
{
    private const string TestKey = "Test_IpcSignal_Scratch";
    private readonly bool _origRole;
    private readonly string _suffix = $".test.{Guid.NewGuid():N}";

    public IpcSignalTests()
    {
        _origRole = SettingsManager.IsUiProcessRole;
        SettingsManager.SetEventNameSuffixForTesting(_suffix);
    }

    public void Dispose()
    {
        SettingsManager.SetEventNameSuffixForTesting(null);
        SettingsManager.SetProcessRole(_origRole);
        SettingsManager.Delete(TestKey);
    }

    [Fact]
    public void PeerSettingsEventName_WithoutOverride_UsesDirectionalNames()
    {
        SettingsManager.SetEventNameSuffixForTesting(null);
        try
        {
            SettingsManager.SetProcessRole(isUiProcess: true);
            Assert.Equal(Program.UiToTraySettingsEventName, SettingsManager.PeerSettingsEventName);

            SettingsManager.SetProcessRole(isUiProcess: false);
            Assert.Equal(Program.TrayToUiSettingsEventName, SettingsManager.PeerSettingsEventName);
        }
        finally
        {
            SettingsManager.SetEventNameSuffixForTesting(_suffix);
        }
    }

    [Fact]
    public void Save_FromUiRole_SignalsOnlyTrayListener()
    {
        using var uiToTray = new EventWaitHandle(false, EventResetMode.AutoReset, Program.UiToTraySettingsEventName + _suffix);
        using var trayToUi = new EventWaitHandle(false, EventResetMode.AutoReset, Program.TrayToUiSettingsEventName + _suffix);
        uiToTray.Reset();
        trayToUi.Reset();

        SettingsManager.SetProcessRole(isUiProcess: true);
        SettingsManager.Save(TestKey, 1);

        Assert.True(uiToTray.WaitOne(100));
        Assert.False(trayToUi.WaitOne(0));
    }

    [Fact]
    public void Save_FromTrayRole_SignalsOnlyUiListener()
    {
        using var uiToTray = new EventWaitHandle(false, EventResetMode.AutoReset, Program.UiToTraySettingsEventName + _suffix);
        using var trayToUi = new EventWaitHandle(false, EventResetMode.AutoReset, Program.TrayToUiSettingsEventName + _suffix);
        uiToTray.Reset();
        trayToUi.Reset();

        SettingsManager.SetProcessRole(isUiProcess: false);
        SettingsManager.Save(TestKey, 2);

        Assert.True(trayToUi.WaitOne(100));
        Assert.False(uiToTray.WaitOne(0));
    }

    [Fact]
    public void BeginBatch_EmitsSingleSignalOnOuterDispose()
    {
        using var uiToTray = new EventWaitHandle(false, EventResetMode.AutoReset, Program.UiToTraySettingsEventName + _suffix);
        uiToTray.Reset();

        SettingsManager.SetProcessRole(isUiProcess: true);
        using (SettingsManager.BeginBatch())
        {
            SettingsManager.Save(TestKey, 10);
            SettingsManager.Save(TestKey, 11);
            Assert.False(uiToTray.WaitOne(0));
        }

        Assert.True(uiToTray.WaitOne(100));
    }
}
