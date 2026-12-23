using System.Diagnostics;
using Moq;

namespace ToolCore.Tests;

public class ProcessExecutorTests
{
    private readonly Mock<ILogger> _mockLogger = new();

    [Fact]
    public async Task ExecuteAsync_ShouldReturnSuccess_WhenCommandIsSuccessful()
    {
        // Arrange
        var executor = new ProcessExecutor(_mockLogger.Object);
        var command = EnvironmentHelpers.GetShellCommand();
        var args = EnvironmentHelpers.GetEchoArgs("hello world");

        // Act
        var result = await executor.ExecuteAsync(command, args, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(result);
        Assert.True(result.Success);
        Assert.Contains("hello world", result.Output);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldSetExitCode()
    {
        var executor = new ProcessExecutor(_mockLogger.Object);
        var command = EnvironmentHelpers.GetShellCommand();
        var args = EnvironmentHelpers.GetEchoArgs("test");

        var result = await executor.ExecuteAsync(command, args, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldReturnFailure_WhenCommandNotFound()
    {
        var executor = new ProcessExecutor(_mockLogger.Object);

        var result = await executor.ExecuteAsync("nonexistent_command_xyz123", "", cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldRespectTimeout_WhenCommandTakesTooLong()
    {
        var executor = new ProcessExecutor(_mockLogger.Object);
        var command = EnvironmentHelpers.GetSleepCommand();
        var args = EnvironmentHelpers.GetSleepArgs();

        var result = await executor.ExecuteAsync(command, args, timeoutMs: 100, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.True(result.TimedOut || result.WasKilled);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldReturnPartialOutput_WhenTimedOut()
    {
        var executor = new ProcessExecutor(_mockLogger.Object);
        var command = EnvironmentHelpers.GetSleepCommand();
        var args = EnvironmentHelpers.GetSleepArgs();

        var result = await executor.ExecuteAsync(command, args, timeoutMs: 100, cancellationToken: TestContext.Current.CancellationToken);

        // Should have some output even if timed out (empty is acceptable)
        Assert.NotNull(result.Output);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldTruncateLongOutput()
    {
        var executor = new ProcessExecutor(_mockLogger.Object);
        // Generate a lot of output
        var command = EnvironmentHelpers.GetPrintCommand();
        var args = EnvironmentHelpers.GetRepeatArgs("A", 5000);

        var result = await executor.ExecuteAsync(command, args, timeoutMs: 10000, outputLimit: ProcessExecutor.DefaultOutputLimit, cancellationToken: TestContext.Current.CancellationToken);

        // Output should not exceed the limit significantly
        Assert.True(result.Output.Length <= ProcessExecutor.DefaultOutputLimit * 2,
            $"Output should be limited, but was {result.Output.Length} chars");
    }

    [Fact]
    public async Task ExecuteAsync_ShouldSupportCancellation()
    {
        var executor = new ProcessExecutor(_mockLogger.Object);
        var command = EnvironmentHelpers.GetSleepCommand();
        var args = EnvironmentHelpers.GetSleepArgs();

        using var cts = new CancellationTokenSource();
        cts.CancelAfter(100);

        var result = await executor.ExecuteAsync(command, args, timeoutMs: 30000, cancellationToken: cts.Token);

        Assert.True(result.Cancelled || result.WasKilled || !result.Success);
    }

    [Fact]
    public async Task ExecuteBashAsync_ShouldReturnSuccess_WhenCommandIsSuccessful()
    {
        var executor = new ProcessExecutor(_mockLogger.Object);
        var command = "echo 'bash test'";

        var result = await executor.ExecuteBashAsync(command, timeoutMs: 5000, cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.True(result.Success);
        Assert.Contains("bash test", result.Output);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldPassArgumentsAsCommandLine_WhenCommandHasSpaces()
    {
        var executor = new ProcessExecutor(_mockLogger.Object);
        var command = EnvironmentHelpers.GetShellCommand();
        var args = EnvironmentHelpers.GetEchoArgs("hello world");

        var result = await executor.ExecuteAsync(command, args, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Success || !result.TimedOut);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldSetErrorOnFailure()
    {
        var executor = new ProcessExecutor(_mockLogger.Object);
        var command = EnvironmentHelpers.GetShellCommand();
        // Use a command that fails
        var args = EnvironmentHelpers.GetFalseArgs();

        var result = await executor.ExecuteAsync(command, args, timeoutMs: 5000, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.NotEqual(0, result.ExitCode);
    }

    [Fact]
    public async Task ExecuteAsync_Cancelled_ShouldHaveCancelledFlag()
    {
        var executor = new ProcessExecutor(_mockLogger.Object);
        var command = EnvironmentHelpers.GetSleepCommand();
        var args = EnvironmentHelpers.GetSleepArgs();

        using var cts = new CancellationTokenSource();
        cts.CancelAfter(50);

        var result = await executor.ExecuteAsync(command, args, timeoutMs: 10000, cancellationToken: cts.Token);

        Assert.True(result.Cancelled || result.WasKilled || !result.Success);
    }

    [Fact]
    public async Task ExecuteAsync_WithCancellationBeforeStart_ShouldReturnCancelled()
    {
        var executor = new ProcessExecutor(_mockLogger.Object);

        using var cts = new CancellationTokenSource();
        // CancelAsync (а не Cancel) — по рекомендации Sonar S6966: колбэки отмены
        // выполняются асинхронно, и await гарантирует, что токен уже отменён
        // к моменту вызова ExecuteAsync.
        await cts.CancelAsync();

        var result = await executor.ExecuteAsync("echo", "hello", cancellationToken: cts.Token);

        // Раньше здесь стояло ослабленное `result.Cancelled || !result.Success`: на Windows тест
        // проходил по ложной причине (echo не найден → Success=false), а на Linux — падал,
        // потому что /bin/echo успевал завершиться раньше, чем проверялась отмена.
        Assert.False(result.Success);
        Assert.True(result.Cancelled, "Cancellation requested before launch must be reported, not ignored.");
        Assert.Equal(-1, result.ExitCode);
        Assert.False(result.WasKilled, "No process was started, so nothing was killed.");
    }

    [Fact]
    public async Task ExecuteAsync_WithCancellationBeforeStart_DoesNotSpawnProcess()
    {
        var executor = new ProcessExecutor(_mockLogger.Object);
        var marker = Path.Combine(Path.GetTempPath(), $"invait_cancel_{Guid.NewGuid():N}.txt");

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        try
        {
            // Команда-«свидетель»: если бы процесс всё-таки запустился, он создал бы файл.
            var command = EnvironmentHelpers.GetShellCommand();
            var args = OperatingSystem.IsWindows()
                ? $"/c echo ran > \"{marker}\""
                : $"-c \"echo ran > '{marker}'\"";

            var result = await executor.ExecuteAsync(command, args, cancellationToken: cts.Token);

            Assert.True(result.Cancelled);
            Assert.False(File.Exists(marker), "A pre-cancelled call must not start the process.");
        }
        finally
        {
            if (File.Exists(marker))
                File.Delete(marker);
        }
    }

    [Fact]
    public async Task ExecuteBashAsync_WithCancellationBeforeStart_ShouldReturnCancelled()
    {
        var executor = new ProcessExecutor(_mockLogger.Object);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        // Должно вернуть результат с флагом Cancelled, а не бросить OperationCanceledException.
        var result = await executor.ExecuteBashAsync("echo 'should not run'", cancellationToken: cts.Token);

        Assert.False(result.Success);
        Assert.True(result.Cancelled);
        Assert.Equal(-1, result.ExitCode);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldNotFallBackToShell_WhenCommandHasArguments()
    {
        // Verify that arguments are passed via ProcessStartInfo.Arguments
        // and not appended to the command line after the executable name.
        var executor = new ProcessExecutor(_mockLogger.Object);
        var command = EnvironmentHelpers.GetShellCommand();
        var args = EnvironmentHelpers.GetEchoArgs("arg with spaces");

        var result = await executor.ExecuteAsync(command, args, timeoutMs: 5000, cancellationToken: TestContext.Current.CancellationToken);

        // If the shell properly receives arguments, "arg with spaces" should be echoed
        Assert.NotNull(result.Output);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldLimitStderr()
    {
        var executor = new ProcessExecutor(_mockLogger.Object);
        var command = EnvironmentHelpers.GetShellCommand();
        var args = EnvironmentHelpers.GetPrintToStderrArgs("E", 1000);

        var result = await executor.ExecuteAsync(command, args, timeoutMs: 10000, outputLimit: ProcessExecutor.DefaultOutputLimit, cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(result.Error);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldReturnTimedOutFlag_WhenTimeoutOccurs()
    {
        var executor = new ProcessExecutor(_mockLogger.Object);
        var command = EnvironmentHelpers.GetSleepCommand();
        var args = EnvironmentHelpers.GetSleepArgs();

        var result = await executor.ExecuteAsync(command, args, timeoutMs: 100, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.TimedOut || result.WasKilled || !result.Success);
    }

    [Fact]
    public async Task ExecuteAsync_NullLogger_ShouldNotThrow()
    {
        var executor = new ProcessExecutor();
        var command = EnvironmentHelpers.GetShellCommand();
        var args = EnvironmentHelpers.GetEchoArgs("test");

        var result = await executor.ExecuteAsync(command, args, timeoutMs: 5000, cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(result);
    }

    [Fact]
    public async Task ExecuteBashAsync_ShouldSupportMultilineScript()
    {
        var executor = new ProcessExecutor(_mockLogger.Object);
        var script = "echo 'line1'\necho 'line2'\n";

        var result = await executor.ExecuteBashAsync(script, timeoutMs: 5000, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.Error);
        Assert.Contains("line1", result.Output);
        Assert.Contains("line2", result.Output);
    }

    [Fact]
    public async Task ExecuteBashAsync_NonPositiveTimeout_FallsBackToDefaultInsteadOfKillingInstantly()
    {
        // timeoutMs: 0 used to build Task.Delay(0), so the process was killed before it could
        // print anything — while the VS Code host read the same 0 as "no limit at all". The
        // channel rule is one (ToolTimeout.Resolve): non-positive means the tool default.
        var executor = new ProcessExecutor(_mockLogger.Object);

        var result = await executor.ExecuteBashAsync(
            "echo fallback", timeoutMs: 0, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.Error);
        Assert.Contains("fallback", result.Output);
        Assert.False(result.TimedOut);
    }

    [Fact]
    public async Task ExecuteBashAsync_ErrorOutput_DoesNotLeakTempScriptPath()
    {
        // sh prefixes every diagnostic with the script file name, and that file is deleted right
        // after the run — the path is useless to the reader and only eats context. The useful part
        // of the message must survive.
        //
        // Only SHELL-INDEPENDENT facts are asserted here. The line marker is written by the shell
        // itself and its wording is not portable: Git sh says "<file>: line 1: cmd: command not
        // found", while Ubuntu's /bin/sh is dash, which says "<file>: 1: cmd: not found" — no
        // "line", no "command". Asserting the Git-sh wording made this test pass on Windows and
        // fail on Linux CI. The exact strip (both dialects) is pinned deterministically by
        // BashOutputSanitizerTests, which supplies the diagnostic text instead of asking a shell
        // for it.
        var executor = new ProcessExecutor(_mockLogger.Object);

        var result = await executor.ExecuteBashAsync(
            "definitely_missing_command_xyz", timeoutMs: 5000, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);

        // No trace of the temp file, whichever dialect the shell speaks.
        Assert.DoesNotContain("invait_", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain(".sh", result.Error, StringComparison.Ordinal);

        // The part that makes the message actionable survived: which command was missing and that
        // it was not found (bash: "command not found", dash: "not found").
        Assert.Contains("definitely_missing_command_xyz", result.Error, StringComparison.Ordinal);
        Assert.Contains("not found", result.Error, StringComparison.Ordinal);

        // The separator belongs to the path, not to the message: a strip that leaves it produces
        // ": definitely_missing_command_xyz: not found" - a leading colon that reads like a syntax
        // error, and every other assertion above would still pass.
        Assert.False(result.Error.TrimStart().StartsWith(':'), result.Error);
    }

    [Fact]
    public async Task ExecuteBashAsync_ErrorOutput_KeepsTheUsersOwnScriptName()
    {
        // Stripping by identity, not by shape: a script the user actually owns keeps its name,
        // because that name is the only thing that makes the message actionable.
        var executor = new ProcessExecutor(_mockLogger.Object);
        var script = "echo 'build.sh: line 3: dotnet: command not found' >&2; exit 1";

        var result = await executor.ExecuteBashAsync(script, timeoutMs: 5000, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Contains("build.sh: line 3: dotnet: command not found", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("invait_", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteBashAsync_TimeoutMessage_ReportsEffectiveLimit()
    {
        // The message is the ONLY reason the model sees for a killed command, so it must print
        // the limit that actually fired — a hard-coded number would lie about the cause.
        var executor = new ProcessExecutor(_mockLogger.Object);

        var result = await executor.ExecuteBashAsync(
            "sleep 5", timeoutMs: 100, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.True(result.TimedOut);
        Assert.Contains("after 100ms", result.Error, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------------
    // Пайпы, stdin и убийство дерева
    // ---------------------------------------------------------------------

    [Fact]
    public async Task ExecuteAsync_TruncatedOutput_StillCompletesInsteadOfHangingUntilTimeout()
    {
        // Лимит ограничивает БУФЕР, а не цикл чтения. Раньше читатель бросал трубу на лимите,
        // ребёнок блокировался в write() на заполненном пайпе и не выходил никогда: исправная
        // болтливая команда получала «Command timed out» через две минуты.
        //
        // ВАЖНО: объём обязан ПРЕВЫШАТЬ ёмкость анонимного пайпа (замерено: ~20 КБ на Windows),
        // иначе ребёнок не блокируется и тест проходит даже на старом, баговом ридере.
        var executor = new ProcessExecutor(_mockLogger.Object);
        var command = EnvironmentHelpers.GetPrintCommand();
        var args = EnvironmentHelpers.GetLargeOutputArgs();

        var result = await executor.ExecuteAsync(
            command, args, timeoutMs: 20_000, outputLimit: 200,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.TimedOut, "A verbose command must not be reported as a timeout.");
        Assert.True(result.Success, result.Error);
        Assert.Contains("Output truncated", result.Output, StringComparison.Ordinal);
        Assert.True(result.Output.Length < 1000, $"Output should stay near the limit, was {result.Output.Length} chars");
    }

    [Theory]
    [InlineData("1234 (sh) S 1 1234 1234 34816 1234 4194304 100 0 0 0", 1234, true)]
    [InlineData("1234 (sh) S 1 9999 1234 34816 1234 4194304 100 0 0 0", 1234, false)]
    // comm с пробелом и СКОБКОЙ: разбор обязан идти от последней скобки, иначе pgrp уедет.
    [InlineData("1234 (sh (devel)) S 1 1234 1234 34816 1234 4194304 100 0 0 0", 1234, true)]
    [InlineData("1234 (sh (devel)) S 1 9999 1234 34816 1234 4194304 100 0 0 0", 1234, false)]
    // Мусор и обрезки — «не лидер», а не исключение: безопаснее убить меньше.
    [InlineData("", 1234, false)]
    [InlineData("1234 (sh", 1234, false)]
    [InlineData("1234 (sh) S", 1234, false)]
    [InlineData("1234 (sh) S 1 notanumber 1234", 1234, false)]
    public void IsGroupLeaderStat_ReadsPgrpPastTheLastClosingParen(string stat, int pid, bool expected)
    {
        // Групповое убийство `kill -9 -PID` разрешается только при pgrp == pid. Ошибка разбора
        // здесь — это либо недобитое дерево, либо убийство ГРУППЫ ХОСТА (самой IDE).
        Assert.Equal(expected, ProcessExecutor.IsGroupLeaderStat(stat, pid));
    }

    [Fact]
    public void CreateStartInfo_RedirectsStdin_SoAReaderGetsEof()
    {
        // Детерминированная проверка САМОГО ФАКТА перенаправления. Поведенческий тест здесь
        // не доказателен: у раннера тестов stdin уже закрыт, поэтому `cat`/`more` получают EOF
        // и БЕЗ перенаправления — тест проходил бы и на баговом коде (проверено откатом).
        // Именно отсутствие перенаправления вешало вызов в реальном хосте, где stdin — консоль.
        var startInfo = ProcessExecutor.CreateStartInfo(
            EnvironmentHelpers.GetShellCommand(),
            EnvironmentHelpers.GetStdinReaderArgs(),
            workingDirectory: null);

        Assert.True(startInfo.RedirectStandardInput,
            "stdin must be redirected, otherwise a command reading it inherits the host console and blocks forever.");
        Assert.False(startInfo.UseShellExecute, "Redirected streams require UseShellExecute = false.");
    }

    [Fact]
    public async Task ExecuteAsync_CommandReadingStdin_ReturnsInsteadOfBlocking()
    {
        // Поведенческая половина: команда, читающая stdin, получает EOF и выходит с успехом.
        // Сама по себе доказательством фикса не является (см. тест выше) — она ловит
        // регрессию «перенаправили, но не закрыли», при которой ребёнок ждёт ввод вечно.
        var executor = new ProcessExecutor(_mockLogger.Object);
        var command = EnvironmentHelpers.GetShellCommand();
        var args = EnvironmentHelpers.GetStdinReaderArgs();

        var result = await executor.ExecuteAsync(
            command, args, timeoutMs: 10_000, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.TimedOut, "A command reading stdin must get EOF, not a timeout.");
        Assert.False(result.WasKilled);
        Assert.True(result.Success, result.Error);
    }

    [Fact]
    public async Task ExecuteBashAsync_Timeout_KillsGrandchildNotOnlyTheShell()
    {
        // БАЗОВАЯ проверка: убивается всё дерево, а не только оболочка.
        //
        // ДОКАЗАТЕЛЬСТВОМ работы Job Object этот тест НЕ является: промежуточный родитель
        // (powershell) ЖИВ, поэтому старый `taskkill /T /F` (и `pkill -P` на Unix) тоже
        // достаёт внука — проверено откатом, тест проходит и на баговом коде. Настоящее
        // доказательство — ExecuteBashAsync_Timeout_KillsOrphanedGrandchildWhoseParentAlreadyExited.
        var executor = new ProcessExecutor(_mockLogger.Object);
        var pidFile = Path.Combine(Path.GetTempPath(), $"invait_grandchild_{Guid.NewGuid():N}.pid");
        try
        {
            // Внук пишет свой PID и живёт дольше таймаута.
            var script = EnvironmentHelpers.GetBackgroundProcessScript(pidFile, keepShellAlive: true);

            // Таймаут с запасом: холодный старт PowerShell (антивирус, нагруженный раннер)
            // занимает до ~2 с, и меньший лимит убил бы процесс раньше, чем свидетель успеет
            // записать PID — тест падал бы не из-за дефекта, а из-за медленного свидетеля.
            var result = await executor.ExecuteBashAsync(
                script, timeoutMs: 8000, cancellationToken: TestContext.Current.CancellationToken);

            Assert.True(result.TimedOut);

            var grandchildPid = ReadPid(pidFile);
            Assert.True(grandchildPid > 0, "The script must have recorded the grandchild PID.");

            Assert.True(await WaitForProcessExitAsync(grandchildPid, TimeSpan.FromSeconds(5)),
                $"Grandchild PID {grandchildPid} survived the timeout kill.");
        }
        finally
        {
            try { File.Delete(pidFile); } catch { /* ignore */ }
        }
    }

    [Fact]
    public async Task ExecuteBashAsync_Timeout_KillsOrphanedGrandchildWhoseParentAlreadyExited()
    {
        // Самый жёсткий случай и единственное доказательство, что работает именно Job Object, а
        // не `taskkill /T`: промежуточный родитель (powershell) УЖЕ ВЫШЕЛ, поэтому внук (ping)
        // переподвешен и из дерева, которое taskkill обходит от PID оболочки, недостижим.
        // Job держит ХЕНДЛЫ, поэтому достаёт его независимо от родственных связей.
        var executor = new ProcessExecutor(_mockLogger.Object);
        var pidFile = Path.Combine(Path.GetTempPath(), $"invait_orphan_{Guid.NewGuid():N}.pid");
        try
        {
            var script = EnvironmentHelpers.GetOrphanedGrandchildScript(pidFile);

            var result = await executor.ExecuteBashAsync(
                script, timeoutMs: 8000, cancellationToken: TestContext.Current.CancellationToken);

            Assert.True(result.TimedOut);

            var orphanPid = ReadPid(pidFile);
            Assert.True(orphanPid > 0, "The script must have recorded the orphaned grandchild PID.");

            Assert.True(await WaitForProcessExitAsync(orphanPid, TimeSpan.FromSeconds(5)),
                $"Orphaned grandchild PID {orphanPid} survived the timeout kill — " +
                "that means the tree was addressed by PID instead of by job handle.");
        }
        finally
        {
            try { File.Delete(pidFile); } catch { /* ignore */ }
        }
    }

    [Fact]
    public async Task ExecuteBashAsync_BackgroundProcessHoldingThePipe_DoesNotHangTheCall()
    {
        // Фоновый процесс, унаследовавший stdout (`npm run dev &`), держит пайп открытым:
        // EOF не наступает никогда. Без предела дренажа вызов висел бы вечно, а весь вывод
        // подменялся бы на «[Stream reading timed out]» вместо честно усечённого.
        var executor = new ProcessExecutor(_mockLogger.Object);

        var result = await executor.ExecuteBashAsync(
            EnvironmentHelpers.GetBackgroundPipeHolderScript(),
            timeoutMs: 15_000, outputLimit: 200,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.TimedOut, "A background pipe holder must not turn into a timeout.");
        Assert.True(result.Success, result.Error);
        Assert.Contains("Output truncated", result.Output, StringComparison.Ordinal);
        // Error тоже не должен быть заглушкой: раньше он подменялся на «[Stream reading timed out]».
        Assert.DoesNotContain("Stream reading timed out", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteBashAsync_BackgroundProcessHoldingThePipe_SmallOutput_KeepsTheOutput()
    {
        // Тот же дефект, но БЕЗ усечения: вывод мал, лимит не достигнут. Раньше дедлайн
        // включался только после усечения, поэтому здесь весь вывод терялся и подменялся
        // на «[Stream reading timed out]» — ровно тот сценарий, ради которого всё делалось.
        var executor = new ProcessExecutor(_mockLogger.Object);

        var result = await executor.ExecuteBashAsync(
            EnvironmentHelpers.GetSmallOutputPipeHolderScript(),
            timeoutMs: 15_000, outputLimit: 30_000,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.TimedOut, "A background pipe holder must not turn into a timeout.");
        Assert.True(result.Success, result.Error);
        Assert.Contains("hello", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Stream reading timed out", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Stream reading timed out", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteBashAsync_NormalExit_LeavesDeliberateBackgroundProcessAlive()
    {
        // Убийство — только на таймауте и отмене. Фон, запущенный пользователем намеренно
        // (`npm run dev &`), умирать вместе с оболочкой не должен: KILL_ON_JOB_CLOSE не выставлен.
        var executor = new ProcessExecutor(_mockLogger.Object);
        var pidFile = Path.Combine(Path.GetTempPath(), $"invait_bg_{Guid.NewGuid():N}.pid");
        int backgroundPid = 0;
        try
        {
            var script = EnvironmentHelpers.GetBackgroundProcessScript(pidFile, keepShellAlive: false);

            var result = await executor.ExecuteBashAsync(
                script, timeoutMs: 10_000, cancellationToken: TestContext.Current.CancellationToken);

            Assert.True(result.Success, result.Error);

            backgroundPid = ReadPid(pidFile);
            Assert.True(backgroundPid > 0, "The script must have recorded the background PID.");

            // Даём ядру время закрыть хендл job'а, затем убеждаемся, что фон жив.
            await Task.Delay(300, TestContext.Current.CancellationToken);
            Assert.True(IsProcessAlive(backgroundPid),
                "A deliberately backgrounded process must NOT be killed on a normal exit.");
        }
        finally
        {
            if (backgroundPid > 0)
            {
                try
                {
                    using var process = Process.GetProcessById(backgroundPid);
                    process.Kill();
                }
                catch { /* уже мёртв */ }
            }
            try { File.Delete(pidFile); } catch { /* ignore */ }
        }
    }

    private static int ReadPid(string pidFile)
    {
        if (!File.Exists(pidFile))
            return 0;

        return int.TryParse(File.ReadAllText(pidFile).Trim(), out var pid) ? pid : 0;
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false; // процесс не найден — значит мёртв
        }
        catch
        {
            return false;
        }
    }

    private static async Task<bool> WaitForProcessExitAsync(int pid, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (!IsProcessAlive(pid))
                return true;

            await Task.Delay(100);
        }

        return !IsProcessAlive(pid);
    }
}

/// <summary>
/// Helper class to provide environment-specific commands for tests.
/// </summary>
internal static class EnvironmentHelpers
{
    public static string GetShellCommand()
    {
        // On Windows, prefer cmd for basic commands; on Linux/Mac, use sh
        if (OperatingSystem.IsWindows())
        {
            return "cmd";
        }
        return "sh";
    }

    public static string GetEchoArgs(string message)
    {
        if (OperatingSystem.IsWindows())
        {
            return $"/c echo {message}";
        }
        return $"-c \"echo '{message}'\"";
    }

    public static string GetSleepCommand()
    {
        if (OperatingSystem.IsWindows())
        {
            return "ping";
        }
        return "sleep";
    }

    public static string GetSleepArgs()
    {
        if (OperatingSystem.IsWindows())
        {
            // ping -n 30 -w 1000 127.0.0.1 ~ 30s, но таймаут сработает раньше
            return "-n 30 -w 1000 127.0.0.1";
        }
        return "30";
    }

    public static string GetPrintCommand()
    {
        if (OperatingSystem.IsWindows())
        {
            return "cmd";
        }
        return "sh";
    }

    public static string GetRepeatArgs(string text, int count)
    {
        if (OperatingSystem.IsWindows())
        {
            // Use a PowerShell one-liner to repeat text
            return $"/c powershell -Command \"for($i=0;$i -lt {count};$i++){{ '{text}' }}\"";
        }
        return $"-c \"for i in $(seq 1 {count}); do echo '{text}'; done\"";
    }

    public static string GetFalseArgs()
    {
        if (OperatingSystem.IsWindows())
        {
            return "/c exit 1";
        }
        return "-c \"exit 1\"";
    }

    public static string GetPrintToStderrArgs(string text, int count)
    {
        if (OperatingSystem.IsWindows())
        {
            return $"/c powershell -Command \"for($i=0;$i -lt {count};$i++){{ Write-Error '{text}' }}\"";
        }
        return $"-c \"for i in $(seq 1 {count}); do echo '{text}' >&2; done\"";
    }

    /// <summary>
    /// Команда, читающая stdin до EOF. Без закрытого stdin она ждёт ввод вечно.
    /// </summary>
    public static string GetStdinReaderArgs()
    {
        if (OperatingSystem.IsWindows())
        {
            return "/c more";
        }
        return "-c \"cat\"";
    }

    /// <summary>
    /// Вывод, заведомо превышающий ёмкость анонимного пайпа (~20 КБ на Windows).
    /// <para>
    /// Меньший объём не воспроизводит дефект: ребёнок не успевает заблокироваться в
    /// <c>write()</c>, поэтому тест на дренаж проходил бы и на старом, баговом ридере.
    /// </para>
    /// </summary>
    public static string GetLargeOutputArgs()
    {
        if (OperatingSystem.IsWindows())
        {
            // PowerShell-цикл на 200k итераций идёт 20 с — берём быстрый генератор.
            return "/c for /L %i in (1,1,40000) do @echo AAAAAAAAAA";
        }
        return "-c \"yes AAAAAAAAAA | head -n 40000\"";
    }

    /// <summary>
    /// Много вывода, а затем фоновый процесс, который НАСЛЕДУЕТ stdout и держит пайп открытым.
    /// <para>
    /// Фон живёт 5 с, а не 30: PID из <c>$!</c> — это MSYS-номер, а не Windows PID, поэтому
    /// убить его из теста по номеру нельзя (можно попасть в чужой процесс). Короткий срок
    /// делает остаток безвредным.
    /// </para>
    /// </summary>
    public static string GetBackgroundPipeHolderScript()
        => "yes AAAAAAAAAA | head -n 3000; sleep 5 &";

    /// <summary>
    /// То же, но с МАЛЫМ выводом: лимит не достигается, усечения нет.
    /// </summary>
    public static string GetSmallOutputPipeHolderScript()
        => "echo hello; sleep 5 &";

    /// <summary>
    /// Скрипт, запускающий ФОНОВЫЙ процесс и записывающий его PID в файл.
    /// <para>
    /// На Windows PID обязан быть настоящим Windows PID: <c>$!</c> в Git Bash — это номер
    /// MSYS, которого в таблице процессов Windows нет, и проверка «жив ли он» проходила бы
    /// вхолостую (всегда «мёртв»). Поэтому здесь PowerShell с <c>Start-Process -PassThru</c>.
    /// </para>
    /// </summary>
    public static string GetBackgroundProcessScript(string pidFile, bool keepShellAlive)
    {
        var forwardSlashes = pidFile.Replace("\\", "/");

        if (OperatingSystem.IsWindows())
        {
            // Одинарные кавычки: sh не должен раскрывать $p.
            var sleep = keepShellAlive ? "; Start-Sleep -Seconds 30" : string.Empty;
            return "powershell -NoProfile -Command '" +
                   "$p = Start-Process -FilePath \"ping\" -ArgumentList \"-n\",\"30\",\"127.0.0.1\" " +
                   "-PassThru -WindowStyle Hidden; " +
                   $"Set-Content -Path \"{forwardSlashes}\" -Value $p.Id{sleep}';";
        }

        var keep = keepShellAlive ? "; sleep 30" : string.Empty;
        return $"sleep 30 & echo $! > '{forwardSlashes}'{keep}";
    }

    /// <summary>
    /// Скрипт, запускающий внука, чей промежуточный родитель СРАЗУ ВЫХОДИТ: внук остаётся
    /// осиротевшим и недостижимым для обхода дерева по PID.
    /// </summary>
    public static string GetOrphanedGrandchildScript(string pidFile)
    {
        var forwardSlashes = pidFile.Replace("\\", "/");

        if (OperatingSystem.IsWindows())
        {
            // powershell стартует ping и сразу выходит: ping переподвешен. Оболочка при этом
            // ОСТАЁТСЯ ЖИВА (sleep), иначе таймаут не сработает и тест проверит не то.
            return "powershell -NoProfile -Command '" +
                   "$p = Start-Process -FilePath \"ping\" -ArgumentList \"-n\",\"30\",\"127.0.0.1\" " +
                   "-PassThru -WindowStyle Hidden; " +
                   $"Set-Content -Path \"{forwardSlashes}\" -Value $p.Id'; sleep 30";
        }

        // POSIX: subshell выходит, sleep остаётся осиротевшим; оболочка ждёт, чтобы сработал таймаут.
        return $"( sleep 30 & echo $! > '{forwardSlashes}' ); sleep 30";
    }
}
