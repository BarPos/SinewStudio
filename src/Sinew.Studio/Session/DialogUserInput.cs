using Avalonia.Controls;
using Avalonia.Threading;
using BarPos.Sinew.Runtime;
using Sinew.Studio.Views;

namespace Sinew.Studio.Session;

/// <summary>
/// Answers a script's questions with a <see cref="QuestionDialog"/> over the Studio window. The engine
/// asks on its worker thread, which waits while the dialog is open. What the script tells the user
/// between questions (choices, why an answer was refused) appears in the next dialog and in the console.
/// </summary>
internal sealed class DialogUserInput(Func<Window?> owner, Action<string> echo, Action stopRun) : IUserInput
{
    private readonly List<string> _said = [];

    public bool IsInteractive => true;

    public string? Ask(string prompt) => Show(prompt, hidden: false);

    public string? AskHidden(string prompt) => Show(prompt, hidden: true);

    public void Tell(string message)
    {
        lock (_said)
        {
            _said.Add(message);
        }

        echo(message + "\n");
    }

    private string? Show(string prompt, bool hidden)
    {
        string[] said;
        lock (_said)
        {
            said = [.. _said];
            _said.Clear();
        }

        string? answer = Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (owner() is not { } window)
            {
                return null;
            }

            var dialog = new QuestionDialog(prompt, said, hidden);
            return await dialog.ShowDialog<string?>(window);
        }).GetAwaiter().GetResult();

        if (answer is null)
        {
            stopRun();
        }
        else
        {
            echo(prompt + (hidden ? "••••" : answer) + "\n");
        }

        return answer;
    }
}
