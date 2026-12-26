using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Shared.Contracts;

namespace ToolCore;

/// <summary>
/// Исполнитель внешних процессов (git, dotnet, sh), адаптированный для .NET Standard 2.0.
/// Обеспечивает жесткие таймауты, ограничение памяти и убийство всего дерева процессов.
/// </summary>
public class ProcessExecutor(ILogger logger)
{
    private readonly ILogger _logger = logger ?? new NullLogger();

    public ProcessExecutor() : this(new NullLogger())
    {
    }

    public const int DefaultOutputLimit = 30_000; // ~30 KB
    public const int MaxOutputLines = 50_000;

    private static readonly Dictionary<string, string> NonInteractiveEnv = new()
    {
        ["TERM"] = "dumb",                       // тупая консоль - никакого интерактива
        ["NO_COLOR"] = "1",                      // отключает ANSI-цвета
        ["GIT_PAGER"] = "cat",                   // git без пейджера
        ["GIT_CONFIG_PARAMETERS"] = "'color.ui=false'",
        ["GIT_TERMINAL_PROMPT"] = "0",           // запрещает Git запрашивать пароль
        ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",   // убирает телеметрию dotnet
        ["DOTNET_CLI_UI_LANGUAGE"] = "en-US",    // английский вывод dotnet
        ["DOTNET_NOLOGO"] = "true",              // убирает приветствие dotnet
        ["DOTNET_TERMINAL_LOGGER"] = "0",        // отключает terminal logger (перерисовку строк)
        ["LANG"] = "en_US.UTF-8",                // UTF-8 для утилит
        ["LC_ALL"] = "en_US.UTF-8",
    };

    public static void ConfigureNonInteractiveEnvironment(ProcessStartInfo startInfo)
    {
        foreach (var kvp in NonInteractiveEnv)
        {
            startInfo.EnvironmentVariables[kvp.Key] = kvp.Value;
        }
    }

    public static string? FindGitSh()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            // На Linux/macOS sh обычно в /bin/sh или /usr/bin/sh
            var shPath = GetFullPathCommand("sh");
            if (shPath != null) return shPath;
        }

        if (GetFullPathCommand("sh.exe") != null)
            return "sh.exe";

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            string[] registryPaths = [
                @"SOFTWARE\GitForWindows",
                @"SOFTWARE\WOW6432Node\GitForWindows"
            ];

            foreach (var path in registryPaths)
            {
                try
                {
                    using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(path);
                    if (key?.GetValue("InstallPath") is string installPath && !string.IsNullOrEmpty(installPath))
                    {
                        var shPath = Path.Combine(installPath, "bin", "sh.exe");
                        if (File.Exists(shPath))
                            return shPath;
                    }
                }
                catch
                {
                    // Игнорируем ошибки доступа к реестру
                }
            }

            var defaultPath = @"C:\Program Files\Git\bin\sh.exe";
            if (File.Exists(defaultPath)) return defaultPath;
        }

        return null;
    }

    private static string? GetFullPathCommand(string commandName)
    {
        if (commandName.Contains(Path.DirectorySeparatorChar) || commandName.Contains(Path.AltDirectorySeparatorChar))
        {
            return File.Exists(commandName) ? commandName : null;
        }

        var extensions = Environment.GetEnvironmentVariable("PATHEXT")?.Split(';')
            ?? [".exe", ".com", ".bat", ".cmd"];

        var paths = Environment.GetEnvironmentVariable("PATH")?.Split(Path.PathSeparator) ?? [];

        // Безопасность: Убираем текущую папку из приоритета поиска, сначала ищем в системе
        var searchPaths = paths.Concat([Directory.GetCurrentDirectory()]);

        var fileNameExt = Path.GetExtension(commandName).ToUpperInvariant();
        var hasExecutableExtension = !string.IsNullOrEmpty(fileNameExt) && extensions.Contains(fileNameExt);

        foreach (var directory in searchPaths)
        {
            if (string.IsNullOrEmpty(directory)) continue;
            var fullPathWithOriginalName = Path.Combine(directory, commandName);

            if (hasExecutableExtension && File.Exists(fullPathWithOriginalName))
            {
                return fullPathWithOriginalName;
            }

            // На non-Windows исполняемые файлы не имеют расширения (.exe и т.д.)
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && File.Exists(fullPathWithOriginalName))
            {
                return fullPathWithOriginalName;
            }

            foreach (var ext in extensions)
            {
                var candidatePath = Path.ChangeExtension(fullPathWithOriginalName, ext);
                if (File.Exists(candidatePath))
                {
                    return candidatePath;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Прямой запуск исполняемого файла с передачей аргументов
    /// </summary>
    /// <param name="ownProcessGroup">
    /// Истина, только если ВЫ САМИ обернули запуск так, что процесс стал лидером собственной
    /// группы (на Unix — <c>setsid -w</c>). Разрешает групповое убийство <c>kill -9 -PID</c>.
    /// Если группа унаследована от хоста, групповое убийство задело бы чужие процессы,
    /// поэтому по умолчанию false и убийство идёт по PID.
    /// </param>
    public async Task<ProcessResult> ExecuteAsync(
        string command,
        string arguments,
        string? workingDirectory = null,
        int timeoutMs = ToolTimeout.DefaultExecuteMs,
        int outputLimit = DefaultOutputLimit,
        CancellationToken cancellationToken = default,
        bool ownProcessGroup = false)
    {
        // Правило канала (ToolTimeout.Resolve): неположительное значение — это дефолт
        // исполнителя, а НЕ «без ограничения». Иначе Task.Delay(0) ниже убивал бы процесс
        // мгновенно, то есть одно и то же поле 0 значило бы на двух хостах противоположное.
        timeoutMs = ToolTimeout.Resolve(timeoutMs, ToolTimeout.DefaultExecuteMs);

        // Отмена, запрошенная ДО старта, должна уважаться: процесс не запускаем вообще.
        // Иначе исход зависит от гонки «успел ли процесс завершиться раньше, чем мы проверим
        // токен» — на Linux `echo` выходит за пару миллисекунд и результат становится Success.
        var preCancelled = TryGetPreCancelledResult(cancellationToken);
        if (preCancelled != null)
            return preCancelled;

        try
        {
            _logger.Log($"Executing command: {command} (arguments redacted)");

            string? fullCommand;
            if (command == "sh")
            {
                fullCommand = FindGitSh();
                if (fullCommand == null)
                {
                    return new ProcessResult { Success = false, Error = "Git sh not found. Bash execution is unavailable." };
                }
            }
            else
            {
                fullCommand = GetFullPathCommand(command);
                if (fullCommand == null)
                {
                    return new ProcessResult { Success = false, Error = $"Failed to find executable: {command} in system PATH." };
                }
            }

            var startInfo = CreateStartInfo(fullCommand, arguments, workingDirectory);

            return await RunProcessInternalAsync(startInfo, timeoutMs, outputLimit, cancellationToken, ownProcessGroup);
        }
        catch (Exception ex)
        {
            _logger.Log($"Process initialization error: {ex.Message}", "ERROR");
            return new ProcessResult { Success = false, Error = $"Initialization failed: {ex.Message}" };
        }
    }

    /// <summary>
    /// Собирает <see cref="ProcessStartInfo"/> для запуска команды.
    /// <para>
    /// Вынесено в internal-шов, чтобы тест мог проверить перенаправление stdin НАПРЯМУЮ.
    /// Поведенческий тест этого не доказывает: у раннера тестов stdin уже закрыт, поэтому
    /// команда, читающая stdin, получает EOF и БЕЗ перенаправления — тест проходил бы и на
    /// баговом коде. Здесь же проверяется сам факт перенаправления.
    /// </para>
    /// </summary>
    internal static ProcessStartInfo CreateStartInfo(
        string fullCommand,
        string arguments,
        string? workingDirectory)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fullCommand,
            Arguments = arguments,
            // stdin ПЕРЕНАПРАВЛЯЕТСЯ и закрывается сразу после старта: иначе команда,
            // читающая stdin (`cat` без аргументов, `read`, `ssh`), наследует консоль хоста
            // и блокируется навсегда. Таймаут не отличит это от работы, поэтому вызов висел
            // до лимита и рапортовал «Command timed out» об исправной команде.
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory
        };

        ConfigureNonInteractiveEnvironment(startInfo);

        return startInfo;
    }

    /// <summary>
    /// Запуск bash-скрипта/команды через временный файл.
    /// Надёжнее, чем '-c': нет проблем с экранированием кавычек и лимитом длины командной строки.
    /// </summary>
    public async Task<ProcessResult> ExecuteBashAsync(
        string bashScript,
        string? workingDirectory = null,
        int timeoutMs = ToolTimeout.DefaultCommandMs,
        int outputLimit = DefaultOutputLimit,
        CancellationToken cancellationToken = default)
    {
        timeoutMs = ToolTimeout.Resolve(timeoutMs, ToolTimeout.DefaultCommandMs);

        // Как и ExecuteAsync: не создаём временный файл и не спавним sh, если отмена уже запрошена.
        // Без этой проверки Task.Delay ниже бросил бы OperationCanceledException вместо
        // возврата результата с флагом Cancelled.
        var preCancelled = TryGetPreCancelledResult(cancellationToken);
        if (preCancelled != null)
            return preCancelled;

        var shPath = FindGitSh();
        if (shPath == null)
        {
            return new ProcessResult { Success = false, Error = "Git sh not found. Cannot execute bash commands." };
        }

        // Unix: оборачиваем запуск в `setsid -w`, чтобы оболочка стала ЛИДЕРОМ СВОЕЙ ГРУППЫ.
        // Без этого группа наследуется от хоста, и групповое убийство либо не работает, либо
        // задевает чужие процессы (см. KillProcessTreeUnix).
        var setsidPath = FindSetsid();
        var fileName = setsidPath ?? shPath;

        // Временный файл со скриптом — снимает проблемы экранирования и длины командной строки.
        var tempScript = Path.Combine(Path.GetTempPath(), $"invait_{Guid.NewGuid():N}.sh");
        try
        {
            // netstandard2.0 не имеет File.WriteAllTextAsync — используем синхронную запись.
            File.WriteAllText(tempScript, bashScript, new UTF8Encoding(false));

            await Task.Delay(100, cancellationToken); // чуть ожидаем, а то файл не всегда создается
            if (!File.Exists(tempScript))
                return new ProcessResult { Success = false, Error = "Failed to create TMP sh file" };

            // sh <файл> — скрипт передаётся через stdin файла, а не через аргументы.
            // С setsid: `setsid -w <sh> <файл>` — -w держит обёртку живой до выхода оболочки,
            // поэтому PID, который мы отслеживаем, — это лидер группы, а не его потомок.
            var arguments = setsidPath != null
                ? $"-w \"{shPath}\" \"{tempScript}\""
                : $"\"{tempScript}\"";
            var result = await ExecuteAsync(
                fileName, arguments, workingDirectory, timeoutMs, outputLimit, cancellationToken,
                // Только когда МЫ обернули запуск в setsid, группа наша и групповое убийство
                // безопасно. Проверять это пробой ps нельзя: если setsid нет, PID оболочки
                // может случайно совпасть с PGID хоста, и kill -9 -PID задел бы хост.
                ownProcessGroup: setsidPath != null);

            // sh подставляет имя файла в каждое диагностическое сообщение, а файл удаляется ниже
            // в finally — то есть путь бесполезен для читателя и только съедает контекст.
            // Санитайзер живёт здесь, потому что только здесь известен ТОЧНЫЙ путь: слой отображения
            // (UIBlazor) угадывал бы по форме и вырезал бы имя скрипта пользователя.
            result.Output = BashOutputSanitizer.Sanitize(result.Output, tempScript);
            result.Error = BashOutputSanitizer.Sanitize(result.Error, tempScript);

            return result;
        }
        finally
        {
            try { File.Delete(tempScript); } catch { /* Игнорируем ошибку удаления временного файла */ }
        }
    }
    private async Task<ProcessResult> RunProcessInternalAsync(
        ProcessStartInfo startInfo,
        int timeoutMs,
        int outputLimit,
        CancellationToken cancellationToken,
        bool ownProcessGroup)
    {
        using var process = new Process { StartInfo = startInfo };

        if (!process.Start())
        {
            return new ProcessResult { Success = false, Error = "Failed to start process." };
        }

        // Закрываем stdin сразу: команда, читающая его, получает EOF и выходит, а не блокируется.
        // Это тот же принцип, что и NonInteractiveEnv (TERM=dumb, GIT_TERMINAL_PROMPT=0):
        // интерактив в этом канале невозможен, и молчаливое ожидание ввода — не ответ.
        try { process.StandardInput.Close(); } catch { /* процесс уже вышел — закрывать нечего */ }

        var processId = process.Id;

        // Job Object — единственный способ убить дерево, не адресуя его по PID (см. ProcessJob).
        // null означает «job недоступен»: тогда ниже сработает фолбэк по номеру.
        using var job = ProcessJob.TryCreate(process, _logger);
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        process.EnableRaisingEvents = true;
        process.Exited += (s, e) => tcs.TrySetResult(true);

        if (process.HasExited)
        {
            tcs.TrySetResult(true);
        }

        // Три независимых сигнала: выход процесса, таймаут, отмена.
        // Таймаут НЕ связываем с токеном отмены, чтобы не путать отмену с таймаутом.
        var exitTask = tcs.Task;

        // Читаем потоки асинхронно, поблочно и с лимитом. exitTask нужен ридеру, чтобы
        // ограничить дренаж только ПОСЛЕ выхода процесса (см. PostExitDrainGraceMs).
        var stdoutTask = ReadStreamLimitedAsync(process.StandardOutput, outputLimit, exitTask);
        var stderrTask = ReadStreamLimitedAsync(process.StandardError, outputLimit, exitTask);

        var timeoutTask = Task.Delay(timeoutMs, CancellationToken.None);
        var cancelTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancelReg = cancellationToken.Register(() => cancelTcs.TrySetResult(true));
        if (cancellationToken.IsCancellationRequested) cancelTcs.TrySetResult(true);
        var cancelTask = cancelTcs.Task;

        var completed = await Task.WhenAny(exitTask, timeoutTask, cancelTask);

        var timedOut = completed == timeoutTask;
        var cancelled = completed == cancelTask;
        var wasKilled = false;

        if (timedOut || cancelled)
        {
            wasKilled = true;
            await KillProcessTreeAsync(processId, job, ownProcessGroup, process); // Жестко убиваем всё дерево процессов

            await Task.WhenAny(exitTask, Task.Delay(1000, CancellationToken.None));

            // Убийство — не гарантия, а попытка. Молчаливая утечка осиротевшего процесса
            // выглядела как «всё хорошо»: вызов возвращал таймаут, а процесс продолжал жечь CPU.
            if (!HasExited(process))
            {
                _logger.Log($"Process tree kill did not take effect: PID {processId} is still alive.", "WARNING");
            }
        }

        // Защищаем чтение стримов от вечного зависания зомби-процессов
        var streamsTimeout = Task.Delay(2000, CancellationToken.None);
        var readAllStreamsTask = Task.WhenAll(stdoutTask, stderrTask);

        if (await Task.WhenAny(readAllStreamsTask, streamsTimeout) == streamsTimeout)
        {
            _logger.Log($"Process streams reading timed out for PID {processId}.", "WARNING");
        }

        // Наблюдаем исключение брошенной задачи: иначе оно всплывает как unobserved task
        // exception уже на финализаторе (AbandonRead + dispose процесса дают ObjectDisposedException).
        // Само сообщение всё равно заменяется заглушкой ниже — важен только факт наблюдения.
        if (stdoutTask.Status != TaskStatus.RanToCompletion) _ = stdoutTask.Exception;
        if (stderrTask.Status != TaskStatus.RanToCompletion) _ = stderrTask.Exception;

        var stdout = stdoutTask.Status == TaskStatus.RanToCompletion
            ? await stdoutTask : "[Stream reading timed out]";
        var stderr = stderrTask.Status == TaskStatus.RanToCompletion
            ? await stderrTask : "[Stream reading timed out]";

        var exitCode = -1;
        try { exitCode = process.ExitCode; } catch { }

        var suffix = wasKilled
            ? (cancelled ? "\nProcess was cancelled by the caller." : $"\nCommand timed out after {timeoutMs}ms.")
            : string.Empty;

        var result = new ProcessResult
        {
            Success = exitCode == 0 && !wasKilled,
            Output = stdout,
            Error = string.Join("\n", stderr, suffix).Trim('\n'),
            ExitCode = exitCode,
            TimedOut = timedOut,
            Cancelled = cancelled,
            WasKilled = wasKilled
        };

        if (!result.Success && !wasKilled && !string.IsNullOrEmpty(stdout))
        {
            result.Error = string.Join("\n", stdout, stderr).Trim();
        }

        return result;
    }

    /// <summary>Маркер усечения: он идёт В НАЧАЛО удержанного текста, а не в конец.</summary>
    private const string TruncatedMarker = "\n[... Output truncated due to size/line limit ...]\n";

    /// <summary>
    /// Маркер обрыва дренажа: пайп остался открытым после выхода процесса (его держит
    /// фоновый потомок), поэтому часть вывода могла не дойти.
    /// </summary>
    private const string IncompleteMarker = "\n[... Output may be incomplete: the pipe was still held after the process exited ...]\n";

    /// <summary>
    /// Сколько ждать закрытия пайпа ПОСЛЕ выхода процесса, прежде чем бросить дренаж.
    /// <para>
    /// Нужно для фонового процесса, унаследовавшего stdout (<c>npm run dev &amp;</c>): он
    /// держит пайп открытым, EOF не наступает никогда, и без этого предела вызов висел бы
    /// вечно, а весь вывод подменялся бы на «[Stream reading timed out]».
    /// </para>
    /// <para>
    /// Пока процесс ЖИВ, дренаж не ограничен по времени: медленная машина не должна
    /// превращать исправную болтливую команду в таймаут — именно это и было багом.
    /// </para>
    /// </summary>
    private const int PostExitDrainGraceMs = 500;

    /// <summary>
    /// Общий бюджет на обход дерева через <c>pgrep -P</c> (Unix-фолбэк). Один на весь обход,
    /// а не по 3 с на узел: путь таймаута обязан быть ограничен сверху, иначе дерево из N узлов
    /// при зависшем pgrep съедает клиентский grace.
    /// </summary>
    private const int DescendantWalkBudgetMs = 3000;

    /// <summary>
    /// Читает поток до EOF, удерживая не больше <paramref name="outputLimit"/> символов.
    /// <para>
    /// ВАЖНО: лимит ограничивает БУФЕР, а не цикл чтения. Раньше здесь стоял <c>break</c> по
    /// достижении лимита, и это вешало вызов: читатель бросал трубу, ребёнок блокировался в
    /// <c>write()</c> на заполненном пайпе и никогда не выходил, <c>Exited</c> не приходил, и
    /// <c>Task.WhenAny</c> ждал таймаут — то есть исправная болтливая команда получала
    /// «Command timed out» через две минуты. Теперь избыток ВЫЧЕРПЫВАЕТСЯ до EOF и отбрасывается.
    /// </para>
    /// <para>
    /// Отмена здесь не проверяется намеренно: цикл обязан дренировать пайп, а отмену закрывает
    /// убийство процесса (EOF приходит само). Прерванное чтение — это и есть незакрытая труба.
    /// </para>
    /// </summary>
    private static async Task<string> ReadStreamLimitedAsync(
        StreamReader reader, int outputLimit, Task processExitTask)
    {
        var sb = new StringBuilder();
        var buffer = new char[4096];
        var totalCharsRead = 0;
        var linesCount = 0;
        var truncated = false;
        var drainAbandoned = false;
        int read;

        // Дедлайн дренажа действует ВСЕГДА, а не только после усечения: фоновый процесс,
        // унаследовавший stdout (`npm run dev &`), держит пайп открытым и при МАЛОМ выводе
        // тоже — без этого весь вывод подменялся бы на «[Stream reading timed out]».
        // Пока процесс ЖИВ, задача не завершается (см. WaitForDrainDeadlineAsync), поэтому
        // гонка безопасна: она срабатывает только после выхода + PostExitDrainGraceMs.
        var drainDeadline = WaitForDrainDeadlineAsync(processExitTask, PostExitDrainGraceMs);

        while (true)
        {
            var readTask = reader.ReadAsync(buffer, 0, buffer.Length);

            // Гонка нужна именно с ЧТЕНИЕМ, а не проверкой после него: фоновый процесс,
            // который молчит, вообще не даёт ReadAsync завершиться.
            if (await Task.WhenAny(readTask, drainDeadline).ConfigureAwait(false) != readTask)
            {
                // WhenAny при одновременном завершении НЕ гарантирует выбор readTask:
                // если чтение успело вернуть последний блок ровно к дедлайну, без этой
                // проверки блок терялся бы молча.
                if (!readTask.IsCompleted)
                {
                    AbandonRead(readTask);
                    drainAbandoned = true;
                    break;
                }
            }

            read = await readTask.ConfigureAwait(false);
            if (read <= 0)
                break;

            if (truncated)
                continue;

            for (var i = 0; i < read; i++)
            {
                if (buffer[i] == '\n') linesCount++;
            }

            if (totalCharsRead + read > outputLimit || linesCount > MaxOutputLines)
            {
                var allowed = Math.Min(read, outputLimit - totalCharsRead);
                if (allowed > 0)
                {
                    sb.Append(buffer, 0, allowed);
                }

                truncated = true;
                continue;
            }

            sb.Append(buffer, 0, read);
            totalCharsRead += read;
        }

        if (truncated)
        {
            sb.Insert(0, TruncatedMarker);
        }

        // Обрыв дренажа по дедлайну — тоже потеря вывода, и она обязана быть видна: иначе
        // модель получит обрезанный текст как полный (тот же класс, что и молчаливая потеря).
        if (drainAbandoned)
        {
            sb.Append(IncompleteMarker);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Завершается, когда процесс вышел и после этого прошло <paramref name="graceMs"/>.
    /// Пока процесс жив, задача не завершается — то есть дренаж не ограничен по времени.
    /// </summary>
    private static async Task WaitForDrainDeadlineAsync(Task processExitTask, int graceMs)
    {
        await processExitTask.ConfigureAwait(false);
        await Task.Delay(graceMs).ConfigureAwait(false);
    }

    /// <summary>
    /// Бросает незавершённое чтение, не оставляя необработанного исключения: поток закроется
    /// вместе с процессом, и брошенная задача завершится ошибкой, которую никто не ждёт.
    /// <para>
    /// Наблюдаем и Faulted, и Canceled: без второго случая отмена чтения (поток закрыт
    /// извне) осталась бы ненаблюдённой.
    /// </para>
    /// </summary>
    private static void AbandonRead(Task readTask)
    {
        _ = readTask.ContinueWith(
            t => { _ = t.Exception; },
            TaskContinuationOptions.ExecuteSynchronously);
    }

    /// <summary>
    /// Проверка «процесс мёртв» без исключений.
    /// <para>
    /// При исключении возвращается <c>false</c> (то есть «не смогли убедиться, что мёртв»):
    /// этот метод — детектор утечки, и ответ «мёртв» при аварии подавлял бы ровно то
    /// предупреждение, ради которого он написан.
    /// </para>
    /// </summary>
    private static bool HasExited(Process process)
    {
        try { return process.HasExited; }
        catch { return false; }
    }

    /// <summary>
    /// Возвращает результат «отменено до запуска», если токен уже отменён, иначе null.
    /// Процесс при этом не создаётся, поэтому WasKilled остаётся false.
    /// </summary>
    private static ProcessResult? TryGetPreCancelledResult(CancellationToken cancellationToken)
    {
        if (!cancellationToken.IsCancellationRequested)
            return null;

        return new ProcessResult
        {
            Success = false,
            Cancelled = true,
            ExitCode = -1,
            Error = "Process was not started: the operation was cancelled before launch.",
        };
    }

    /// <summary>
    /// Кроссплатформенное убийство всего дерева процессов для .NET Standard 2.0.
    /// </summary>
    private async Task KillProcessTreeAsync(int pid, ProcessJob? job, bool ownProcessGroup, Process process)
    {
        // Job Object — основной путь: убийство идёт по ХЕНДЛУ, поэтому переиспользование PID
        // невозможно, а внуки, чей родитель уже вышел, из дерева не выпадают.
        //
        // `TerminateJobObject == false` НЕ означает «нужен фолбэк по PID»: job НАЗНАЧЕН, и
        // адресация по номеру вернула бы ровно ту опасность (переиспользование PID), от
        // которой job и защищает. Пустой job — это «убивать нечего».
        if (job is { IsValid: true })
        {
            if (!job.Terminate())
            {
                _logger.Log($"TerminateJobObject failed for PID {pid}; the tree may still be alive.", "WARNING");
            }

            return;
        }

        if (pid <= 0) return;

        // Процесс уже вышел — убивать нечего. Без этой проверки мы ушли бы в фолбэк по PID
        // (job для вышедшего процесса не создаётся), то есть в адресацию по номеру, который
        // мог быть переиспользован — ровно та опасность, от которой job и защищает.
        if (HasExited(process))
            return;

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            // Фолбэк: job не назначился (вложенные job'ы запрещены, нет прав). Адресация по
            // номеру здесь — принятая цена, но она не молчит: причина уже залогирована в
            // ProcessJob.TryCreate.
            RunDetached("taskkill", $"/T /F /PID {pid}");
            return;
        }

        // Unix: если запуск обёрнут в setsid, группа НАША и групповое убийство безопасно —
        // только оно достаёт осиротевшего внука. Иначе — обход сверху вниз, пока родитель
        // ещё ЖИВ (см. KillProcessTreeUnix).
        await KillProcessTreeUnixAsync(pid, ownProcessGroup);
    }

    /// <summary>
    /// Путь к <c>setsid</c>, если он есть. Только Unix: на Windows такого механизма нет
    /// (там работает Job Object).
    /// </summary>
    private static string? FindSetsid()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return null;

        return GetFullPathCommand("setsid");
    }

    /// <summary>
    /// Убивает потомков <paramref name="pid"/> и сам процесс.
    /// <para>
    /// Два пути, и выбор между ними — не оптимизация, а вопрос безопасности:
    /// </para>
    /// <list type="number">
    /// <item>
    /// Если процесс — ЛИДЕР СВОЕЙ ГРУППЫ (мы запустили его через <c>setsid -w</c>), то
    /// <c>kill -9 -PID</c> адресует ровно наше дерево. Это единственный способ достать
    /// ОСИРОТЕВШЕГО внука: обход по родительским номерам его уже не найдёт.
    /// </item>
    /// <item>
    /// Если группа НЕ наша (setsid недоступен), групповое убийство запрещено: PGID
    /// наследован от хоста, и такой вызов либо ничего не делает, либо задевает чужие
    /// процессы. Тогда — обход сверху вниз, пока родитель ещё жив.
    /// </item>
    /// </list>
    /// <para>
    /// Признак «группа наша» — ДВА независимых условия: ФАКТ нашего оборачивания в setsid
    /// (параметр, а не проба <c>ps</c>: без setsid PID оболочки может случайно совпасть с PGID
    /// хоста, и проба ответила бы «лидер», разрешив убийство хоста) И подтверждение ядра
    /// по <c>/proc</c> (<see cref="IsOwnGroupLeader"/>).
    /// </para>
    /// </summary>
    private async Task KillProcessTreeUnixAsync(int pid, bool ownProcessGroup)
    {
        // Групповое убийство — только если группа ДЕЙСТВИТЕЛЬНО наша. Флага оборачивания
        // недостаточно: `setsid` форкается, если сам оказался лидером группы (PID совпал с
        // PGID хоста после переиспользования номера) — тогда отслеживаемый PID это родитель,
        // а `kill -9 -PID` адресовал бы ГРУППУ ХОСТА, то есть саму IDE.
        //
        // Проверяем ФАКТ по /proc (чтение файла, а не проба ps): PGID процесса равен его PID.
        if (ownProcessGroup && IsOwnGroupLeader(pid))
        {
            RunDetached("kill", $"-9 -{pid}");
            return;
        }

        // Собираем потомков ДО первого убийства: после смерти родителя дети переподвешиваются
        // к init, и найти их по родительскому PID уже нельзя.
        var descendants = await CollectDescendantsAsync(pid);

        // Дети первыми: убийство родителя раньше детей отрывает их от дерева.
        for (var i = descendants.Count - 1; i >= 0; i--)
        {
            RunDetached("kill", $"-9 {descendants[i]}");
        }

        RunDetached("kill", $"-9 {pid}");
    }

    /// <summary>
    /// Является ли <paramref name="pid"/> лидером своей группы — то есть адресует ли
    /// <c>kill -9 -PID</c> ровно его дерево.
    /// <para>
    /// Читается <c>/proc/{pid}/stat</c>, поле 5 (pgrp). Это ФАКТ, а не догадка: проба через
    /// <c>ps</c> могла бы случайно совпасть с PGID хоста и разрешить убийство хоста.
    /// </para>
    /// <para>
    /// Если файла нет (не Linux, нет доступа) — считаем, что НЕ лидер: безопаснее убить
    /// меньше, чем задеть чужое.
    /// </para>
    /// </summary>
    private static bool IsOwnGroupLeader(int pid)
    {
        try
        {
            return IsGroupLeaderStat(File.ReadAllText($"/proc/{pid}/stat"), pid);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Разбор строки <c>/proc/{pid}/stat</c>: лидер ли группы этот PID.
    /// <para>
    /// Вынесено в чистую функцию, чтобы разбор можно было проверить тестом без <c>/proc</c>:
    /// поле comm заключено в скобки и может содержать пробелы и САМИ СКОБКИ (имя процесса
    /// вроде <c>sh (devel)</c>), поэтому разбор идёт от ПОСЛЕДНЕЙ закрывающей скобки, а не
    /// по split целой строки — иначе индекс поля pgrp уехал бы и решение стало бы случайным.
    /// </para>
    /// </summary>
    internal static bool IsGroupLeaderStat(string stat, int pid)
    {
        var close = stat.LastIndexOf(')');
        if (close < 0 || close + 2 >= stat.Length)
            return false;

        var fields = stat.Substring(close + 2).Split(' ');
        // После comm идут: state(3), ppid(4), pgrp(5) — то есть индекс 2 в остатке.
        return fields.Length > 2 && int.TryParse(fields[2], out var pgrp) && pgrp == pid;
    }

    /// <summary>
    /// Все потомки <paramref name="pid"/> в порядке обхода в ширину (родители раньше своих
    /// детей), чтобы убивать список с конца.
    /// </summary>
    private async Task<List<int>> CollectDescendantsAsync(int pid)
    {
        var descendants = new List<int>();
        var queue = new Queue<int>();
        // Посещённые — защита от цикла: при переиспользовании PID «ребёнок» может указать
        // обратно на уже пройденный номер, и без этого обход не закончился бы никогда.
        var visited = new HashSet<int> { pid };
        queue.Enqueue(pid);

        // Бюджет ОДИН на весь обход, а не по 3 с на узел: иначе при зависшем pgrep дерево
        // из N узлов растягивает путь таймаута на 6·N секунд и съедает клиентский grace.
        var deadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(DescendantWalkBudgetMs);

        while (queue.Count > 0)
        {
            var remaining = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
            if (remaining <= 0)
            {
                _logger.Log($"Descendant walk for PID {pid} ran out of its {DescendantWalkBudgetMs}ms budget; " +
                            $"{descendants.Count} descendant(s) found so far will be killed.", "WARNING");
                break;
            }

            foreach (var child in await GetChildPidsAsync(queue.Dequeue(), remaining))
            {
                if (!visited.Add(child))
                    continue;

                descendants.Add(child);
                queue.Enqueue(child);
            }
        }

        return descendants;
    }

    /// <summary>
    /// Прямые дети процесса через <c>pgrep -P</c>. Пустой список — либо детей нет, либо
    /// <c>pgrep</c> недоступен: в обоих случаях это не ошибка, а «идти дальше некуда».
    /// </summary>
    private async Task<List<int>> GetChildPidsAsync(int pid, int budgetMs)
    {
        var children = new List<int>();
        try
        {
            using var pgrep = Process.Start(new ProcessStartInfo
            {
                FileName = "pgrep",
                Arguments = $"-P {pid}",
                RedirectStandardOutput = true,
                // stderr НЕ перенаправляется: нечитаемый перенаправленный поток — это тот же
                // дефект, что и в основном ридере (pgrep заблокируется на записи в полный
                // пайп). Нам нужен только stdout.
                RedirectStandardError = false,
                CreateNoWindow = true,
                UseShellExecute = false,
            });

            if (pgrep == null)
                return children;

            var startedAt = DateTime.UtcNow;

            // Читаем с ТАЙМАУТОМ, а не через ReadToEnd: синхронный ReadToEnd блокирует до EOF,
            // поэтому зависший pgrep не дал бы дойти ни до WaitForExit, ни до Kill — то есть
            // таймаут был бы недостижим ровно в том случае, ради которого написан.
            var outputTask = pgrep.StandardOutput.ReadToEndAsync();
#pragma warning disable VSTHRD103 // Call async methods when in an async method
            var readInTime = outputTask.Wait(budgetMs);
#pragma warning restore VSTHRD103 // Call async methods when in an async method
            // Остаток бюджета, а не тот же budgetMs: два последовательных ожидания по полному
            // бюджету дали бы 2× на узел и свели бы общий дедлайн обхода на нет.
            var leftMs = Math.Max(0, budgetMs - (int)(DateTime.UtcNow - startedAt).TotalMilliseconds);
            var exitedInTime = pgrep.WaitForExit(leftMs);

            if (!readInTime || !exitedInTime)
            {
                // Зависший pgrep нельзя оставлять жить: это путь таймаута, где время критично.
                try { pgrep.Kill(); } catch { /* уже вышел */ }
                _logger.Log($"pgrep -P {pid} did not exit in time; the walk stops here and only " +
                            "the descendants found so far will be killed.", "WARNING");

                // Вывод, который всё же успел прочитаться, НЕ теряем: список детей мог быть
                // уже полностью в руках, даже если сам процесс не вышел.
                if (!readInTime)
                {
                    // Задача чтения бросается — наблюдаем её исключение тем же способом, что и в ридере.
                    AbandonRead(outputTask);
                    return children;
                }
            }

            var outputTaskResult = await outputTask;
            foreach (var line in outputTaskResult.Split('\n'))
            {
                if (int.TryParse(line.Trim(), out var childPid) && childPid > 0)
                    children.Add(childPid);
            }
        }
        catch (Exception ex)
        {
            // pgrep недоступен (минимальные образы) — потомков не узнаем, убиваем только
            // прямого ребёнка. Молчать нельзя: это ровно та утечка, ради которой всё затевалось.
            _logger.Log($"Cannot enumerate child processes of PID {pid}: {ex.Message}. " +
                        "Only the direct child will be killed.", "WARNING");
        }

        return children;
    }

    /// <summary>Запуск внешней утилиты с жёстким ожиданием; ошибки игнорируются.</summary>
    private static void RunDetached(string fileName, string arguments)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                CreateNoWindow = true,
                UseShellExecute = false,
            });
            p?.WaitForExit(3000);
        }
        catch
        {
            // Утилита недоступна в этой системе — не критично: следующая попытка может сработать.
        }
    }

    private class NullLogger : ILogger
    {
        public void Log(string message, string level = "INFO") { }
    }
}
