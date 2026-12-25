namespace PhotinoApp.Host;

/// <summary>
/// Пути standalone-хоста. Одно место, потому что <c>Program.cs</c> (профиль окна) и лог обязаны
/// смотреть в ОДИН каталог.
/// </summary>
public static class HostPaths
{
    /// <summary>
    /// Каталог профиля WebView2 для standalone-приложения.
    /// <para>
    /// Отличается от <c>InvAitChatWebView2</c> (профиль VS и VS Code) намеренно: у standalone
    /// свой localStorage и свои настройки, и общий профиль означал бы, что два приложения
    /// перетирают настройки друг друга.
    /// </para>
    /// <para>
    /// ВАЖНО: сессии сюда НЕ входят. Они лежат в
    /// <see cref="ToolCore.SessionFileStore.DefaultRoot"/> (<c>%LOCALAPPDATA%\InvAitChatWebView2\sessions</c>)
    /// и ОБЩИЕ с VS и VS Code — так сессия переносится между приложениями. Поэтому «удалить папку
    /// приложения» сбрасывает настройки и профиль, но НЕ удаляет историю чата.
    /// </para>
    /// </summary>
    public const string ProfileFolderName = "InvAitChatAppWebView2";

    public static string ProfileRoot()
        => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            ProfileFolderName);

    public static string LogFile() => Path.Combine(ProfileRoot(), "logs", "host.log");
}
