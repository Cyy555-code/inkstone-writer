namespace Inkstone.Mobile.Services;

public interface IMobileDialogService
{
    Task<bool> ConfirmAsync(
        string title,
        string message,
        string accept = "继续",
        string cancel = "取消");

    Task<string?> PromptAsync(
        string title,
        string message,
        string initialValue = "",
        string placeholder = "");

    Task<string?> PickAsync(string title, string cancel, params string[] choices);

    Task AlertAsync(string title, string message, string cancel = "确定");
}

public sealed class MobileDialogService : IMobileDialogService
{
    public Task<bool> ConfirmAsync(
        string title,
        string message,
        string accept = "继续",
        string cancel = "取消") =>
        CurrentPage().DisplayAlertAsync(title, message, accept, cancel);

    public Task<string?> PromptAsync(
        string title,
        string message,
        string initialValue = "",
        string placeholder = "") =>
        CurrentPage().DisplayPromptAsync(
            title,
            message,
            "确定",
            "取消",
            placeholder,
            initialValue: initialValue);

    public Task<string?> PickAsync(string title, string cancel, params string[] choices) =>
        CurrentPage().DisplayActionSheetAsync(title, cancel, null, choices);

    public Task AlertAsync(string title, string message, string cancel = "确定") =>
        CurrentPage().DisplayAlertAsync(title, message, cancel);

    private static Page CurrentPage() => Shell.Current
        ?? Application.Current?.Windows.FirstOrDefault()?.Page
        ?? throw new InvalidOperationException("当前没有可显示对话框的页面。");
}
