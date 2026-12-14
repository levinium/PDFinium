using System.Reflection;
using PDFinium.App.ViewModels;

namespace PDFinium.UiCheck;

/// <summary>
/// A stand-in for the window's dialogs, to drive the main model where a real dialog would wait for
/// someone: Save As answers with a set path, and messages are kept instead of shown. Anything else
/// returns nothing (a cancelled dialog).
/// </summary>
public class ShellStub : DispatchProxy
{
    public string? SavePath { get; set; }

    public List<bool> SaveAsks { get; } = [];

    public List<string> Messages { get; } = [];

    public static (IShell Shell, ShellStub Stub) Create(string? savePath)
    {
        var shell = Create<IShell, ShellStub>();
        var stub = (ShellStub)(object)shell;
        stub.SavePath = savePath;
        return (shell, stub);
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method?.Name)
        {
            case nameof(IShell.PickSavePathAsync):
                SaveAsks.Add(args is [_, bool inDocuments, ..] && inDocuments);
                return Task.FromResult(SavePath);
            case nameof(IShell.ShowMessageAsync):
                Messages.Add($"{args?[0]}: {args?[1]}");
                return Task.CompletedTask;
        }

        var type = method?.ReturnType;
        if (type == null || type == typeof(void))
        {
            return null;
        }

        if (type == typeof(Task))
        {
            return Task.CompletedTask;
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))
        {
            var result = type.GetGenericArguments()[0];
            var value = result.IsValueType ? Activator.CreateInstance(result) : null;
            return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(result).Invoke(null, [value]);
        }

        return type.IsValueType ? Activator.CreateInstance(type) : null;
    }
}
