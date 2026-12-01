using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Exceptions;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;
using ZwiftKit.Gamepad;
using IVirtualGamepad = ZwiftKit.Gamepad.IVirtualGamepad;

namespace ZwiftKit.GamepadApp;

/// <summary>A virtual Xbox 360 (XInput) controller via the ViGEmBus driver.</summary>
public sealed class ViGEmXboxGamepad : IVirtualGamepad
{
    static readonly (XButtons Flag, Xbox360Button Button)[] ButtonMap =
    {
        (XButtons.DPadUp, Xbox360Button.Up), (XButtons.DPadDown, Xbox360Button.Down),
        (XButtons.DPadLeft, Xbox360Button.Left), (XButtons.DPadRight, Xbox360Button.Right),
        (XButtons.Start, Xbox360Button.Start), (XButtons.Back, Xbox360Button.Back),
        (XButtons.LeftThumb, Xbox360Button.LeftThumb), (XButtons.RightThumb, Xbox360Button.RightThumb),
        (XButtons.LeftShoulder, Xbox360Button.LeftShoulder), (XButtons.RightShoulder, Xbox360Button.RightShoulder),
        (XButtons.Guide, Xbox360Button.Guide),
        (XButtons.A, Xbox360Button.A), (XButtons.B, Xbox360Button.B), (XButtons.X, Xbox360Button.X), (XButtons.Y, Xbox360Button.Y),
    };

    readonly ViGEmClient _client;
    readonly IXbox360Controller _pad;

    ViGEmXboxGamepad(ViGEmClient client, IXbox360Controller pad)
    {
        _client = client;
        _pad = pad;
    }

    /// <summary>Creates a virtual controller, or a preview-only stand-in if ViGEmBus isn't installed.</summary>
    public static IVirtualGamepad CreateOrPreview()
    {
        try
        {
            var client = new ViGEmClient();
            var pad = client.CreateXbox360Controller();
            pad.AutoSubmitReport = false;
            pad.Connect();

            // Until the first report that differs from ViGEm's initial (all-zero) state, XInput shows
            // random-ish stick values for the new pad (seen: LX -3356, RX -3255), and an all-zero
            // report is skipped as unchanged. Nudge an axis, then go neutral, so games read a centred pad.
            pad.SetAxisValue(Xbox360Axis.LeftThumbX, 1);
            pad.SubmitReport();
            Thread.Sleep(50);
            pad.SetAxisValue(Xbox360Axis.LeftThumbX, 0);
            pad.SubmitReport();

            return new ViGEmXboxGamepad(client, pad);
        }
        catch (VigemBusNotFoundException)
        {
            return new PreviewOnlyGamepad("ViGEmBus driver not installed — preview only");
        }
        catch (Exception e)
        {
            return new PreviewOnlyGamepad($"Virtual controller unavailable ({e.GetType().Name}) — preview only");
        }
    }

    public string Status => "Virtual Xbox 360 controller connected";
    public bool IsConnected => true;

    public void Submit(GamepadState s)
    {
        foreach (var (flag, button) in ButtonMap) _pad.SetButtonState(button, s.Buttons.HasFlag(flag));
        _pad.SetSliderValue(Xbox360Slider.LeftTrigger, s.LeftTrigger);
        _pad.SetSliderValue(Xbox360Slider.RightTrigger, s.RightTrigger);
        _pad.SetAxisValue(Xbox360Axis.LeftThumbX, s.LeftThumbX);
        _pad.SetAxisValue(Xbox360Axis.LeftThumbY, s.LeftThumbY);
        _pad.SetAxisValue(Xbox360Axis.RightThumbX, s.RightThumbX);
        _pad.SetAxisValue(Xbox360Axis.RightThumbY, s.RightThumbY);
        _pad.SubmitReport();
    }

    public void Dispose()
    {
        try { _pad.Disconnect(); } catch (Exception) { /* already gone */ }
        _client.Dispose();
    }
}
