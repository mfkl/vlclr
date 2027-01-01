using VLCLR.Plugin;

namespace MyPlugin;

[VLCModule("my_filter")]
[VLCCapability("video filter", Score = 0)]
[VLCDescription("Inverts the colors")]
public partial class MyFilter : VLCVideoFilterBase
{
    protected override void ProcessFrame(VLCFrame frame)
    {
        for (int plane = 0; plane < frame.PlaneCount; plane++)
            for (int line = 0; line < frame.GetPlane(plane).VisibleLines; line++)
                foreach (ref byte value in frame.GetVisibleLine(plane, line))
                    value = (byte)~value;
    }
}
