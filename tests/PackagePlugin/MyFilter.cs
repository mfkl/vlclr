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
            foreach (ref byte value in frame.GetPlaneSpan(plane))
                value = (byte)~value;
    }
}
