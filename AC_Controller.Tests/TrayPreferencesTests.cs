using System.IO;
using System.Net;
using System.Text.Json;
using AC_Controller.Models;

namespace AC_Controller.Tests;

public sealed class TrayPreferencesTests
{
    private static readonly GreeSession Device =
        new("001122334455", IPAddress.Loopback, 7000, GreeEncryptionVersion.Ecb, "1234567890123456");

    [Fact]
    public async Task ChangingThemeAndDevicePreservesTheOtherPreferences()
    {
        var saved = new Config { DeviceMac = "000000000001", LastKnownIp = "192.0.2.1", StartWithWindows = true };
        var local = new TrayPreferences(() => saved, _ => { }, settings => saved = settings,
            _ => Task.FromResult<GreeSession?>(null), (_, _) => Task.CompletedTask, (_, ex) => throw ex);
        local.Initialize();

        var light = saved with { DarkMode = false };
        Assert.True(local.SetDarkMode(false));
        Assert.Equal(light, saved);
        await local.RememberAsync(Device, null, default);
        Assert.Equal(light with { DeviceMac = Device.Mac, LastKnownIp = Device.IpAddress.ToString() }, saved);
        Assert.True(local.SetDarkMode(true));
        Assert.True(saved.DarkMode);
    }

    [Fact]
    public async Task FailedThemeWriteKeepsTheChangeAndRetriesEvenForTheSameDevice()
    {
        var saved = new Config { DeviceMac = Device.Mac, LastKnownIp = Device.IpAddress.ToString() };
        var errors = new List<Exception>();
        var local = new TrayPreferences(() => saved, _ => { },
            settings => { if (errors.Count == 0) throw new IOException(); saved = settings; },
            _ => Task.FromResult<GreeSession?>(null), (_, _) => Task.CompletedTask, (_, ex) => errors.Add(ex));
        local.Initialize();

        Assert.False(local.SetDarkMode(false));
        Assert.IsType<IOException>(Assert.Single(errors));
        Assert.True(saved.DarkMode);
        Assert.Equal(saved with { DarkMode = false }, local.Settings);
        await local.RememberAsync(Device, Device, default);
        Assert.Equal(local.Settings, saved);
    }

    [Fact]
    public async Task UnreadableSettingsArePreservedWithoutChangingStartupRegistration()
    {
        var errors = new List<Exception>();
        var writes = 0;
        var registryCalls = 0;
        var local = new TrayPreferences(() => throw new JsonException(), _ => registryCalls++,
            _ => writes++, _ => Task.FromResult<GreeSession?>(null), (_, _) => Task.CompletedTask,
            (_, ex) => errors.Add(ex));
        local.Initialize();
        Assert.False(local.SetDarkMode(false));
        await local.RememberAsync(Device, null, default);
        Assert.Equal(0, writes);
        Assert.False(local.Settings.DarkMode);
        Assert.Equal(0, registryCalls);
        Assert.Equal(Device.Mac, local.Settings.DeviceMac);
        Assert.IsType<JsonException>(Assert.Single(errors));
    }

    [Fact]
    public void DeniedStartupRegistryKeepsLoadedPreferencesAvailable()
    {
        var errors = new List<Exception>();
        var config = new Config { DeviceMac = Device.Mac, StartWithWindows = true };
        var local = new TrayPreferences(() => config, _ => throw new UnauthorizedAccessException(),
            _ => { }, _ => Task.FromResult<GreeSession?>(null), (_, _) => Task.CompletedTask,
            (_, ex) => errors.Add(ex));
        local.Initialize();
        Assert.Same(config, local.Settings);
        Assert.IsType<UnauthorizedAccessException>(Assert.Single(errors));
    }

    [Fact]
    public async Task DeniedSessionReadAllowsDiscoveryWithoutCache()
    {
        var errors = new List<Exception>();
        var local = new TrayPreferences(() => new Config(), _ => { }, _ => { },
            _ => Task.FromException<GreeSession?>(new UnauthorizedAccessException()),
            (_, _) => Task.CompletedTask, (_, ex) => errors.Add(ex));
        Assert.Null(await local.LoadSessionAsync(default));
        Assert.IsType<UnauthorizedAccessException>(Assert.Single(errors));
    }

    [Fact]
    public async Task FailedLocalWritesPreserveLiveSelectionAndRetryOnNextConnection()
    {
        var errors = new List<Exception>();
        var writes = 0;
        var local = new TrayPreferences(() => new Config(), _ => { },
            _ => { if (++writes == 1) throw new IOException(); },
            _ => Task.FromResult<GreeSession?>(null),
            (_, _) => Task.FromException(new UnauthorizedAccessException()), (_, ex) => errors.Add(ex));
        local.Initialize();
        await local.RememberAsync(Device, null, default);
        Assert.Equal(Device.Mac, local.Settings.DeviceMac);
        Assert.Collection(errors, e => Assert.IsType<UnauthorizedAccessException>(e), e => Assert.IsType<IOException>(e));
        await local.RememberAsync(Device, Device, default);
        Assert.Equal(2, writes);
    }

    [Fact]
    public async Task CancellationDuringCacheWriteDoesNotCommitSettings()
    {
        using var lifetime = new CancellationTokenSource();
        var written = false;
        var local = new TrayPreferences(() => new Config(), _ => { }, _ => written = true,
            _ => Task.FromResult<GreeSession?>(null),
            (_, _) => { lifetime.Cancel(); return Task.CompletedTask; }, (_, _) => { });
        local.Initialize();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => local.RememberAsync(Device, null, lifetime.Token));
        Assert.False(written);
        Assert.Null(local.Settings.DeviceMac);
    }
}
