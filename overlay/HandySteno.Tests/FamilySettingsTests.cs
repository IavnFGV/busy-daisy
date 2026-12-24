using Xunit;
using System.IO;
using HandySteno.Overlay;
using Microsoft.Win32;

namespace HandySteno.Tests;

/// <summary>Settings every program of Busy Garden has.</summary>
public class FamilySettingsTests
{
    [Fact]
    public void ResetReturnsEveryChoiceAndKeepsThePlaces()
    {
        var usual = new Preferences();
        var chosen = usual with
        {
            Left = 5, Width = 700, Bar = true, Theme = "dark", Palette = "berry", Language = "en", Animation = false, HideFromCapture = true,
            CheckUpdates = false, ScaleZoomMode = "fisheye", Hotkey = "Ctrl+F1", Minutes = "ollama", MinutesByKind = true,
            MinutesWindow = new(1, 2, 3, 4, false, true),
        };
        Assert.Equal(usual with { Left = 5, Width = 700, Bar = true, MinutesWindow = new(1, 2, 3, 4, false, true) }, chosen.Fresh());
    }

    [Fact]
    public void ABrokenFileStaysBesideTheNewOne()
    {
        var folder = Directory.CreateTempSubdirectory("steno-test-");
        try
        {
            var path = Path.Combine(folder.FullName, "overlay.json");
            File.WriteAllText(path, "{ not json");
            Assert.Equal(SettingsLoss.Broken, Preferences.Load(path).Loss);
            Preferences.SetAside(path);
            Assert.True(new Preferences().Save(path));
            Assert.Equal("{ not json", File.ReadAllText(path + ".broken"));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void StartWithWindowsIsOneLineAndLeavesAnotherCopyAlone()
    {
        var (real, own) = (WindowsStart.RunKey, @"Software\HandySteno-test-" + Guid.NewGuid().ToString("N"));
        WindowsStart.RunKey = own;
        try
        {
            Assert.False(WindowsStart.On);
            Assert.True(WindowsStart.Set(true));
            Assert.True(WindowsStart.On);
            Assert.True(WindowsStart.Set(false));
            using var key = Registry.CurrentUser.OpenSubKey(own, writable: true)!;
            Assert.Empty(key.GetValueNames());
            key.SetValue("HandySteno", "\"C:\\Another\\HandySteno.exe\" --quiet");
            Assert.True(WindowsStart.Set(false));
            Assert.Single(key.GetValueNames());
        }
        finally
        {
            WindowsStart.RunKey = real;
            Registry.CurrentUser.DeleteSubKeyTree(own, throwOnMissingSubKey: false);
        }
    }
}
