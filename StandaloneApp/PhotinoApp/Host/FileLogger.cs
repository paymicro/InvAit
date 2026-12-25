using System.Diagnostics;
using System.Text;
using ToolCore;

namespace PhotinoApp.Host;

/// <summary>
/// <see cref="ILogger"/> для standalone-хоста: пишет в файл рядом с профилем приложения.
/// <para>
/// Аналог <c>InvAit.Utils.Logger</c> (панель Output в VS) и OutputChannel в VS Code — третьего
/// места для логов не заводим, но и молчать нельзя: без файла у пользователя нет ни одной
/// точки наблюдения, а WinExe не имеет консоли.
/// </para>
/// <para>
/// Лог НИКОГДА не бросает: он вызывается из обработчиков, которые обязаны ответить UI, и
/// исключение из записи лога превратило бы отказ диска в потерю ответа инструмента.
/// </para>
/// </summary>
public sealed class FileLogger : ILogger, IDisposable
{
    private readonly object _gate = new();
    private readonly string _path;
    private StreamWriter? _writer;
    private bool _disposed;

    public FileLogger(string path) => _path = path;

    /// <summary>Путь файла — нужен логам и тестам.</summary>
    public string Path => _path;

    public void Log(string message, string level = "INFO")
    {
        // Формат совпадает с InvAit.Utils.Logger: "[HH:mm:ss] [LEVEL] message".
        var line = $"{DateTime.Now:HH:mm:ss} [{level}] {message}";

        lock (_gate)
        {
            if (_disposed)
                return;

            try
            {
                _writer ??= Open();
                _writer.WriteLine(line);
            }
            catch (Exception ex)
            {
                // Единственный безопасный выход: сообщить в отладчик и жить дальше.
                //
                // Писатель СБРАСЫВАЕТСЯ, а не только логируется ошибка: сбой мог случиться уже
                // ПОСЛЕ открытия (диск переполнен, файл подменил антивирус), и тогда `??=`
                // больше никогда не сработает — один транзиентный сбой глушил бы лог до конца
                // сеанса, то есть ровно тогда, когда он нужен для диагностики. Следующая
                // запись откроет файл заново.
                Debug.WriteLine($"[FileLogger] write failed: {ex.Message}");
                ResetWriter();
            }
        }
    }

    private StreamWriter Open()
    {
        var directory = System.IO.Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        // FileShare.ReadWrite: файл должен читаться, пока приложение работает, — иначе
        // диагностика возможна только после выхода, то есть ровно тогда, когда она не нужна.
        var stream = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        return new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            AutoFlush = true,
        };
    }

    /// <summary>
    /// Закрывает писатель, чтобы следующая запись открыла файл заново. Вызывается под замком
    /// из <see cref="Log"/> при сбое записи и из <see cref="Dispose"/>.
    /// </summary>
    private void ResetWriter()
    {
        try
        {
            _writer?.Dispose();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[FileLogger] dispose failed: {ex.Message}");
        }

        _writer = null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;
            ResetWriter();
        }
    }
}
