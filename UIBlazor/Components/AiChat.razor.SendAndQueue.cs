using Radzen;

namespace UIBlazor.Components;

public partial class AiChat : RadzenComponent
{
    public async Task SendMessageAsync(string content) => await SendMessageAsync(content, null);

    public async Task SendMessageAsync(string content, IReadOnlyList<ChatImage>? images)
    {
        // Картинка без текста — валидное сообщение (image-only тур): конвейер от маппера
        // до провайдерских payload'ов его уже умеет. Отказ — только когда пусты И текст,
        // И вложения.
        if (string.IsNullOrWhiteSpace(content) && images is not { Count: > 0 })
            return;

        var userMessage = VisualChatMessage.CreateUser(content, IsShortMessage(content), images);

        ChatService.Session.AddMessage(userMessage);
        await ScrollToBottomAsync();

        // _draining, не только IsLoading: между концом шага дренажа и его следующей проверкой
        // IsLoading уже false, и прямой прогон отсюда пошёл бы параллельно с дренажем — два
        // прогона над одной историей.
        if (IsLoading || _draining)
        {
            // Interject во время стрима: сообщение уже добавлено в сессию сразу после
            // стримящегося сообщения; агентный цикл подхватит его на границе туров
            // (после завершения текущего tool-тура, до следующего LLM-вызова).
            // Если цикла нет (ручное сжатие, хвост прогона) — ответить некому: сжатие идёт
            // по ссылкам и срезает только запланированную середину, так что сообщение
            // переживёт его и в хвосте истории, а дренаж запустит прогон после него.
            if (!_acceptInterjects)
                _messageQueued = true;

            await InvokeAsync(StateHasChanged);
            return;
        }

        await GetAiResponseAsync();
    }

    public async Task HandleCommandAsync(string command)
    {
        // The suggestion menu hands over the bare name ("compress"), while a hand-typed
        // "/compress" keeps its slash. Normalising here means the command is recognised either
        // way, and the dispatcher below compares against BuiltInCommand constants only.
        command = command.Trim().TrimStart('/');

        // Вызов скилла: "skill:{name}". Команда идёт и во время прогона: сам вызов кончается
        // SendMessageAsync, который маршрутизирует сообщение (interject в открытое окно
        // агентного цикла или новый прогон, когда окно закрыто). Ранний IsLoading-возврат
        // молча съедал набранную команду.
        if (command.StartsWith(AiChatInput.SkillCommandPrefix, StringComparison.Ordinal))
        {
            await InvokeSkillAsync(command[AiChatInput.SkillCommandPrefix.Length..]);
            return;
        }

        switch (command)
        {
            case BuiltInCommand.Compress:
                await CompressCommandAsync();
                break;
        }
    }

    /// <summary>
    /// Активация скилла пользователем через слэш-команду.
    /// Загружает содержимое скилла и отправляет его модели как инструкцию.
    /// </summary>
    private async Task InvokeSkillAsync(string skillName)
    {
        if (string.IsNullOrWhiteSpace(skillName)) return;

        // Отключённый скилл — своё сообщение, а не «не найден»: пользователь видит его
        // в настройках и должен понимать, что тот существует, но выключен.
        if (!SkillService.IsSkillEnabled(skillName))
        {
            NotificationService.NotifyError(UiErrorLogger, string.Format(SharedResource.CommandSkillDisabled, skillName), source: "Skill");
            return;
        }

        VsToolResult result;
        try
        {
            var args = JsonUtils.SerializeCompact(new { skillName });
            result = await SkillService.LoadSkillContentMarkDownAsync(args, CancellationToken.None);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to load skill {SkillName}", skillName);
            NotificationService.NotifyError(UiErrorLogger, string.Format(SharedResource.CommandSkillNotFound, skillName), ex.Message, "Skill", ex);
            return;
        }

        if (!result.Success || string.IsNullOrWhiteSpace(result.Result))
        {
            NotificationService.NotifyError(UiErrorLogger, string.Format(SharedResource.CommandSkillNotFound, skillName), result.ErrorMessage, "Skill");
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"The user activated the skill \"{skillName}\" via slash command. Follow its instructions below.");
        sb.AppendLine();
        sb.AppendLine(result.Result.Trim());

        await SendMessageAsync(sb.ToString());
    }

    private async Task CancelResponseAsync() => await _cts.CancelAsync();

    /// <summary>
    /// Runs the user work queued while the chat was busy (<see cref="_compressQueued"/>,
    /// <see cref="_messageQueued"/>). A LOOP, not a single step: answering a queued message
    /// starts a run whose own end may find the next queued item. The re-entrancy guard makes the
    /// inner call a no-op (the finally of the run a step started lands here) so the OUTER loop
    /// keeps ownership and serves the rest in order; the same flag is part of the busy test in
    /// <see cref="SendMessageAsync"/> and <see cref="CompressCommandAsync"/> - between two steps
    /// IsLoading is false, and a send landing there would otherwise start a parallel run.
    /// </summary>
    private async Task DrainQueuedWorkAsync()
    {
        if (_draining)
            return;

        _draining = true;
        try
        {
            while (!IsLoading && (_compressQueued || _messageQueued))
            {
                if (_compressQueued)
                {
                    // Flag cleared BEFORE the await: the drain this compression runs on exit
                    // must not see the same request and compress a second time.
                    _compressQueued = false;
                    await RunQueuedStepAsync(RunCompressAsync, "compress");
                }
                else
                {
                    _messageQueued = false;
                    await RunQueuedStepAsync(GetAiResponseAsync, "answer the queued message");
                }
            }
        }
        finally
        {
            _draining = false;
        }
    }

    /// <summary>
    /// One drain step, isolated: this runs from a <c>finally</c>, so a throw here would both skip
    /// the rest of the queue and REPLACE the exception the caller was unwinding.
    /// </summary>
    private async Task RunQueuedStepAsync(Func<Task> step, string what)
    {
        try
        {
            await step();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Queued work failed: {What}", what);
        }
    }
}
