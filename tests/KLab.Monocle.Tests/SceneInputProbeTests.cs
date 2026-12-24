using System.Text;
using System.Text.Json;
using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class SceneInputProbeTests
{
    [Fact]
    public void Tracker_IsolatesLeftAndRightActivityAndResetsCleanly()
    {
        var tracker = new SceneInputProbeTracker();
        SceneInputProbeSnapshot initial = tracker.GetSnapshot();
        Assert.False(initial.IsActive);
        Assert.Equal(0UL, initial.SampleCount);
        Assert.False(initial.LeftDelta.AnyActivity);
        Assert.False(initial.RightDelta.AnyActivity);

        // Baseline sample establishes zero deltas
        var baseline = SceneHandInputSample.Empty;
        tracker.RecordSample(in baseline, in baseline, timestampUs: 1000);
        SceneInputProbeSnapshot afterBase = tracker.GetSnapshot();
        Assert.True(afterBase.IsActive);
        Assert.Equal(1UL, afterBase.SampleCount);
        Assert.False(afterBase.LeftDelta.AnyActivity);
        Assert.False(afterBase.RightDelta.AnyActivity);

        // Mutate ONLY left hand (trigger pull + index curl + thumbrest touch)
        var leftActive = new SceneHandInputSample(
            TriggerPull: 0.75f,
            TriggerTouch: true,
            ThumbRestTouch: true,
            IndexCurl: 0.80f);
        tracker.RecordSample(in leftActive, in baseline, timestampUs: 2000);

        SceneInputProbeSnapshot leftOnly = tracker.GetSnapshot();
        Assert.True(leftOnly.LeftDelta.AnyActivity);
        Assert.InRange(leftOnly.LeftDelta.MaxTriggerPullDelta, 0.749f, 0.751f);
        Assert.InRange(leftOnly.LeftDelta.MaxFingerCurlDelta, 0.799f, 0.801f);
        Assert.InRange(leftOnly.LeftDelta.MaxDelta, 0.799f, 0.801f);
        Assert.Equal(2, leftOnly.LeftDelta.BooleanTransitions);
        Assert.True(leftOnly.LeftCurrent.ThumbRestTouch);

        // Right hand must remain strictly isolated with zero activity
        Assert.False(leftOnly.RightDelta.AnyActivity);
        Assert.Equal(0f, leftOnly.RightDelta.MaxDelta);
        Assert.Equal(0, leftOnly.RightDelta.BooleanTransitions);

        // Peak hold survives return to zero until reset
        tracker.RecordSample(in baseline, in baseline, timestampUs: 3000);
        SceneInputProbeSnapshot peaked = tracker.GetSnapshot(reset: true);
        Assert.True(peaked.LeftDelta.AnyActivity);
        Assert.InRange(peaked.LeftDelta.MaxDelta, 0.799f, 0.801f);
        Assert.Equal(4, peaked.LeftDelta.BooleanTransitions);

        // After reset: deltas are cleared to zero
        SceneInputProbeSnapshot cleared = tracker.GetSnapshot();
        Assert.False(cleared.LeftDelta.AnyActivity);
        Assert.Equal(0f, cleared.LeftDelta.MaxDelta);
        Assert.Equal(0, cleared.LeftDelta.BooleanTransitions);
        Assert.False(cleared.RightDelta.AnyActivity);

        // Mutate ONLY right hand after reset
        var rightActive = new SceneHandInputSample(
            GripPull: 0.60f,
            ThumbRestTouch: true,
            PinkyCurl: 0.90f);
        tracker.RecordSample(in baseline, in rightActive, timestampUs: 4000);

        SceneInputProbeSnapshot rightOnly = tracker.GetSnapshot();
        Assert.False(rightOnly.LeftDelta.AnyActivity);
        Assert.Equal(0f, rightOnly.LeftDelta.MaxDelta);
        Assert.True(rightOnly.RightDelta.AnyActivity);
        Assert.InRange(rightOnly.RightDelta.MaxGripPullDelta, 0.599f, 0.601f);
        Assert.InRange(rightOnly.RightDelta.MaxFingerCurlDelta, 0.899f, 0.901f);
        Assert.True(rightOnly.RightCurrent.ThumbRestTouch);
    }

    [Fact]
    public async Task AutomationServer_GetSceneInputState_SupportsResetFlag()
    {
        var tracker = new SceneInputProbeTracker();
        var empty = SceneHandInputSample.Empty;
        var active = new SceneHandInputSample(TriggerPull: 0.5f, ThumbRestTouch: true, ThumbCurl: 0.4f);
        tracker.RecordSample(in empty, in empty, 100);
        tracker.RecordSample(in empty, in active, 200);

        var ctrl = new MonocleInputController(runMode: MonocleRunMode.Test);
        var host = new HeadlessMonocleAutomationHost(ctrl, sceneInputProbe: tracker);
        using var server = new MonocleAutomationServer(host);

        string requests =
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"monocle.getSceneInputState\",\"params\":{\"reset\":true}}\n" +
            "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"monocle.getSceneInputState\",\"params\":{\"reset\":false}}\n";

        using var input = new MemoryStream(Encoding.UTF8.GetBytes(requests));
        using var output = new MemoryStream();
        await server.ServeStreamAsync(input, output);

        string[] lines = Encoding.UTF8.GetString(output.ToArray())
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(2, lines.Length);

        using JsonDocument doc1 = JsonDocument.Parse(lines[0]);
        JsonElement r1 = doc1.RootElement.GetProperty("result");
        Assert.True(r1.GetProperty("isActive").GetBoolean());
        Assert.False(r1.GetProperty("left").GetProperty("delta").GetProperty("anyActivity").GetBoolean());
        Assert.True(r1.GetProperty("right").GetProperty("delta").GetProperty("anyActivity").GetBoolean());
        Assert.True(r1.GetProperty("right").GetProperty("current").GetProperty("thumbRestTouch").GetBoolean());

        using JsonDocument doc2 = JsonDocument.Parse(lines[1]);
        JsonElement r2 = doc2.RootElement.GetProperty("result");
        Assert.False(r2.GetProperty("right").GetProperty("delta").GetProperty("anyActivity").GetBoolean());
        Assert.Equal(0f, r2.GetProperty("right").GetProperty("delta").GetProperty("maxDelta").GetSingle());
    }
}
