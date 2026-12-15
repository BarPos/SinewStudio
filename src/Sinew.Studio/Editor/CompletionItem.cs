using Avalonia.Media;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using Sinew.Studio.Lsp;

namespace Sinew.Studio.Editor;

/// <summary>One entry in the completion list, from the language server.</summary>
internal sealed class CompletionItem(LspCompletion completion, double priority) : ICompletionData
{
    public IImage? Image => null;

    public string Text => completion.Label;

    public object Content => completion.Label;

    public object? Description => completion.Detail;

    public double Priority => priority;

    public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
        => textArea.Document.Replace(completionSegment, Text);
}
