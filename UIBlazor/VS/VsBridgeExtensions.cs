namespace UIBlazor.VS;

/// <summary>
/// Shared helpers over <see cref="IVsBridge"/> (used by file tool views).
/// </summary>
public static class VsBridgeExtensions
{
    /// <summary>
    /// Открывает файл в IDE (open_file уже реализован на хостах VS/VS Code).
    /// Возвращает результат; исключения моста проглатываются (лог в обычный консольный канал,
    /// не в Console.Error) — падение моста не должно крешить UI и не должно поднимать
    /// плашку #blazor-error-ui из-за недоступного файла.
    /// </summary>
    public static Task<VsToolResult> OpenFileInIdeAsync(this IVsBridge bridge, string filePath)
        => OpenAsync(bridge, BasicEnum.OpenFile, filePath);

    /// <summary>
    /// Открывает СУЩЕСТВУЮЩИЙ файл: в отличие от <see cref="OpenFileInIdeAsync"/> хост не вправе
    /// создать файл, если его нет (VS Code-хост делает это в open_file). Нужно для пути, взятого
    /// из кеша (метаданные скиллов живут 2 минуты): иначе удалённый пользователем файл
    /// воскресал бы пустым.
    /// </summary>
    public static Task<VsToolResult> OpenExistingFileInIdeAsync(this IVsBridge bridge, string filePath)
        => OpenAsync(bridge, BasicEnum.OpenExistingFile, filePath);

    private static async Task<VsToolResult> OpenAsync(IVsBridge bridge, string action, string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return VsToolResult.Failed(action, "File path is empty");
        }

        try
        {
            return await bridge.ExecuteToolAsync(action, filePath);
        }
        catch (Exception ex)
        {
            await ConsoleUtils.WriteLineAsync($"Failed to open file '{filePath}': {ex.Message}", CancellationToken.None);
            return VsToolResult.Failed(action, ex.Message);
        }
    }
}
