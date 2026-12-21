using PDFinium.Core;

namespace PDFinium.Tests;

/// <summary>Grouping steps, as the colour picker does for everything done while it is open.</summary>
public class UndoStackTests
{
    [Fact]
    public void An_unnamed_group_undoes_as_one_step_named_after_its_first_and_does_not_merge_with_the_step_before()
    {
        var stack = new UndoStack();
        var colour = 0;

        void Set(int value)
        {
            var old = colour;
            colour = value;
            stack.Push(new UndoStep("Change text colour", () => colour = old, () => colour = value, "color"));
        }

        Set(1);
        stack.BeginGroup("");
        Set(2);
        Set(3);
        Set(4);
        stack.EndGroup();

        Assert.Equal("Change text colour", stack.UndoName);
        stack.Undo();
        Assert.Equal(1, colour);
        stack.Redo();
        Assert.Equal(4, colour);
        stack.Undo();
        stack.Undo();
        Assert.Equal(0, colour);
        Assert.False(stack.CanUndo);
    }
}
