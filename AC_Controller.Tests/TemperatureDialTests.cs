using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;

namespace AC_Controller.Tests;

public sealed class TemperatureDialTests
{
    [Theory]
    [InlineData(int.MinValue, 0)]
    [InlineData(16, 0)]
    [InlineData(23, 0.5)]
    [InlineData(30, 1)]
    [InlineData(int.MaxValue, 1)]
    public void ArcPositionUsesTheSetPointScale(int celsius, double expected)
    {
        Assert.Equal(expected, TemperatureDial.GetProgress(celsius));
    }

    [Theory]
    [InlineData(49, 152, 16)]
    [InlineData(130, 11, 23)]
    [InlineData(211, 152, 30)]
    [InlineData(130, 105, null)]
    [InlineData(130, 178, null)]
    public void PointerTracksTheArcInWideAndScaledLayouts(double x, double y, int? expected)
    {
        Assert.Equal(expected, TemperatureDial.TemperatureAt(new Point(x + 50, y), new Size(360, 180), false));
        Assert.Equal(expected, TemperatureDial.TemperatureAt(new Point(x / 2, y / 2 + 10), new Size(130, 110), false));
    }

    [Fact]
    public void DraggingAllowsSomeDriftButCancelsOutsideTheDial()
    {
        var size = new Size(260, 180);
        Assert.Equal(23, TemperatureDial.TemperatureAt(new Point(130, 45), size, true));
        Assert.Null(TemperatureDial.TemperatureAt(new Point(130, 178), size, true));
        Assert.Null(TemperatureDial.TemperatureAt(new Point(400, 100), size, true));
    }

    [Fact]
    public async Task AccessibleReadingTracksDisplayedStateAndKeepsOriginalValue()
    {
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var dial = new TemperatureDial();
                var peer = UIElementAutomationPeer.CreatePeerForElement(dial)!;
                Assert.Equal(AutomationControlType.Text, peer.GetAutomationControlType());
                Assert.Contains("Sem conexão", peer.GetName());
                dial.SetReading(24, false);
                Assert.Contains("desligado", peer.GetName());
                dial.SetReading(35, true);
                Assert.Contains("35 graus Celsius", peer.GetName());
                dial.SetReading(null, true);
                Assert.Contains("Sem conexão", peer.GetName());
                Assert.False(dial.Focusable);
                Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(dial));
                dial.Measure(new Size(130, 90));
                Assert.Equal(new Size(130, 90), dial.DesiredSize);
                finished.SetResult();
            }
            catch (Exception exception)
            {
                finished.SetException(exception);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
