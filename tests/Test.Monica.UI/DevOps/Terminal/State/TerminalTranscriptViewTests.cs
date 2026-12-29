using Monica.DevOps.Terminal.Models;
using Monica.DevOps.UI.Localization;
using Monica.DevOps.UI.Terminal.State;
using Monica.Testing.Localization;
using Monica.UI.Shared.Components.Visual;
using Xunit;

namespace Test.Monica.DevOps.Terminal.State;

public sealed class TerminalTranscriptViewTests
{
    private readonly EchoStringLocalizer<TerminalUIResource> _text = new();

    [Fact]
    public void Selection_ShouldSurviveTailPruningWithoutAttachingAnOrphanToTheNextCommand()
    {
        var session = new TerminalSessionSnapshot("id", "session", "/", default, default, 1, [],
        [
            Line("input", "repeat"), Line("stdout", "tail"), Line("input", "repeat"),
            Line("stdout", "match"), Line("stderr", "Match error"), Line("stderr", "other")
        ], null, null, null);
        var all = new TerminalTranscriptView(session, "all", "", null, _text);
        var key = all.Turns[1].Key;
        Assert.NotEqual(all.Turns[0].Key, key);
        Assert.DoesNotContain("repeat", key);
        var retained = session with
        {
            RemovedOutputLines = 1,
            Output = [Line("system", "") with { Notice = new(TerminalOutputNoticeKind.SessionTruncated, Count: 1) }, .. session.Output.Skip(1)]
        };
        var selected = new TerminalTranscriptView(retained, "stderr", "match", key, _text);

        Assert.Equal(1, selected.CommandTurnCount);
        Assert.False(selected.Turns[0].HasInput);
        Assert.Equal(1, selected.Turns[0].LineCount);
        Assert.Same(selected.Turns[1], selected.Selected);
        Assert.Equal(2, selected.Count("all"));
        Assert.Equal(1, selected.Count("stdout"));
        Assert.Equal("Match error", selected.CopyText);
        Assert.Equal(5, Assert.Single(selected.Lines).Number);
        Assert.Null(new TerminalTranscriptView(retained, "all", "", all.Turns[0].Key, _text).Selected);
    }

    [Fact]
    public void LongCommand_ShouldCountAllErrorsIncludingTheFinalPartialGroup()
    {
        var frames = Enumerable.Range(0, 113).Select(i =>
            Line(i switch { 0 => "input", 65 or 66 or 112 => "stderr", _ => "stdout" }, "line")).ToArray();
        var turn = new TerminalTurn(frames, 0, 0, 1);

        Assert.Equal(113, turn.LineCount);
        Assert.Equal(3, turn.ErrorCount);
        Assert.Equal(36, turn.Marks.Length);
        Assert.Equal(MoVisualRole.Error, turn.Marks[^1]);
    }

    private static TerminalOutputLine Line(string stream, string text) =>
        new() { Stream = stream, Text = text, Timestamp = DateTimeOffset.UnixEpoch };
}
