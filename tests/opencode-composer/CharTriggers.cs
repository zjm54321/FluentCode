using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using FluentCode.Pages.OpenCode;

internal static partial class Program
{
    private static async Task CharTriggers()
    {
        var before = checks;
        var entries = OpenCodeComposerPlusMenu.Entries;
        Check(entries.Select(e => e.Kind).SequenceEqual(new[] { OpenCodeComposerPlusMenuKind.Attach,
            OpenCodeComposerPlusMenuKind.Separator, OpenCodeComposerPlusMenuKind.Command,
            OpenCodeComposerPlusMenuKind.Context, OpenCodeComposerPlusMenuKind.Terminal }), "plus native menu order");
        Check(entries.Where(e => e.Kind != OpenCodeComposerPlusMenuKind.Separator).Select(e => e.Glyph)
            .SequenceEqual(new[] { "\uE723", "\uE945", "\uE168", string.Empty }),
            "plus icons: attach paperclip, lightning for commands, @ mention for context; terminal has no font glyph (shared >_ path icon)");
        Check(entries.Where(e => e.Kind != OpenCodeComposerPlusMenuKind.Separator).Select(e => e.Text)
            .SequenceEqual(new[] { "添加附件", "命令", "上下文", "终端" }), "plus menu labels");
        Check(OpenCodeComposerPlusMenu.TerminalTooltip == "Shell 命令（!）"
            && OpenCodeComposerPlusMenu.IsEnabled(OpenCodeComposerPlusMenuKind.Terminal, true, false, false, true)
            && !OpenCodeComposerPlusMenu.IsEnabled(OpenCodeComposerPlusMenuKind.Terminal, false, false, false, true), "terminal enabled only for editable composer");
        Check(OpenCodeComposerPlusMenu.ContextTooltip == "添加上下文（@）"
            && OpenCodeComposerPlusMenu.ContextUnavailableTooltip == "未连接或未选择目录"
            && OpenCodeComposerPlusMenu.CommandTooltip == "命令（/）", "concise plus-menu tooltips and full-width shortcut parentheses");
        var shell = new OpenCodeComposerShellState();
        shell.Enter();
        Check(shell.Active && !shell.CanSubmit, "shell empty Enter is inert");
        shell.Text = "  \r\n";
        Check(!shell.CanSubmit, "whitespace shell is inert");
        shell.Text = "printf '你好'";
        Check(shell.CanSubmit, "nonempty shell command eligible");
        shell.Exit();
        Check(!shell.Active && shell.Text == "printf '你好'" && !shell.CanSubmit, "exit keeps shell text separately");
        shell.Enter();
        Check(shell.CanSubmit, "reenter restores shell command");
        shell.Reset();
        Check(!shell.Active && shell.Text == "", "slot reset clears shell without touching a normal draft");
        Check(OpenCodeComposerShellState.IsEntry("", "!", 0, 0, false, false)
            && OpenCodeComposerShellState.IsEntry("normal\r\n你好", "!normal\r\n你好", 0, 0, false, false), "bang at offset zero consumes only bang, preserves normal draft");
        Check(OpenCodeComposerShellState.IsEntry("", "!", 1, 0, false, false)
            && OpenCodeComposerShellState.IsEntry("normal", "!normal", 1, 0, false, false), "native post-insertion caret still enters shell for exact leading bang delta");
        Check(!OpenCodeComposerShellState.IsEntry("x", "x!", 1, 0, false, false)
            && !OpenCodeComposerShellState.IsEntry("", "!", 0, 0, true, false)
            && !OpenCodeComposerShellState.IsEntry("", "!", 0, 0, false, true)
            && !OpenCodeComposerShellState.IsEntry("x", "!", 0, 1, false, false), "no shell for midtext, IME, autocomplete or selection replacement");
        Check(OpenCodeComposerShellState.IsExit(true, false, false, 3, "pwd")
            && OpenCodeComposerShellState.IsExit(false, true, false, 0, "pwd")
            && OpenCodeComposerShellState.IsExit(false, false, true, 0, ""), "official Escape, backspace at zero, empty Ctrl+C exits");
        Check(!OpenCodeComposerShellState.IsExit(false, true, false, 1, "pwd")
            && !OpenCodeComposerShellState.IsExit(false, false, true, 0, "pwd"), "backspace elsewhere and nonempty Ctrl+C do not exit");
        Check(OpenCodeComposerPlusMenu.IsEnabled(OpenCodeComposerPlusMenuKind.Attach, true, false, false, false)
            && !OpenCodeComposerPlusMenu.IsEnabled(OpenCodeComposerPlusMenuKind.Attach, true, true, false, true), "attachments retain independent availability and cap");
        foreach (var text in new[] { "@", "@src", "hello @src/a", "hello\n@readme", "\t@readme" })
            Check(OpenCodeComposerCharTriggers.FindMention(text, text.Length).Present, "legal mention: " + text);
        foreach (var text in new[] { "", " ", "@x ", "body@src", "me@example.com", "https://host/@src", "C:/src/@x", "/tmp/@x", "(@src", "@a@b", "@https://host" })
            Check(!OpenCodeComposerCharTriggers.FindMention(text, text.Length).Present, "no mention: " + text);
        Check(!OpenCodeComposerCharTriggers.FindMention("@readme", 3).Present, "no mention mid-token caret");
        foreach (var text in new[] { "/", " /review", "\t/re" })
            Check(OpenCodeComposerCharTriggers.Classify(text, text.Length) == OpenCodeComposerCharTriggerKind.Command, "existing legal command entry " + text);
        foreach (var text in new[] { "body/re", "https://host/re", "//host", "C:/path" })
            Check(OpenCodeComposerCharTriggers.Classify(text, text.Length) == OpenCodeComposerCharTriggerKind.None, "no slash trigger in word/url/path " + text);
        Check(OpenCodeComposerCharTriggers.Classify("/nested/docs", 12) == OpenCodeComposerCharTriggerKind.Command, "nested server name can open a command filter without becoming execution authority");
        Check(OpenCodeComposerInputPolicy.CompletionPrefix(new[] { "review", "review-all" }, "rev") == "review"
            && OpenCodeComposerInputPolicy.CompletionPrefix(new[] { "review", "review-all" }, "review") is null,
            "native slash fixture has multiple matches for prefix completion, then no longer prefix so Tab confirms the row");
        var insert = OpenCodeComposerCharTriggers.ContextInsertion("wordmore", 4);
        Check(insert == (" @ ", 2), "explicit context inserts legal token without destroying neighbouring text");
        Check(OpenCodeComposerCharTriggers.MentionInsertion(new("explorer", false)) == "@explorer "
            && OpenCodeComposerCharTriggers.MentionInsertion(new("review", true)) == "@review ", "official agent and skill insertion uses registered ID");
        var mentionDocument = OpenCodeComposerDocument.Text("看  继续").InsertToken(2, 0,
            new(Guid.NewGuid(), OpenCodeComposerInlineKind.Mention, "explorer", "explorer"));
        Check(mentionDocument.Story == "看 \ufffc 继续" && mentionDocument.Objects.Single().Position == 2,
            "chosen mention occupies one actual native character, not a long-text snap range");
        Check(OpenCodeComposerDocument.Text("看 @explorer 继续").Objects.Count == 0,
            "typed-only mention and its trailing space stay ordinary text");
        Check(mentionDocument.NativeOffset(2) == 2 && mentionDocument.NativeOffset(11) == 3
            && mentionDocument.TextOffset(3) == 11,
            "raw mention serialization offsets are distinct from native one-character caret coordinates");

        using var f = new Fixture();
        var nativeDocument = f.Core.Snapshot.Document;
        OpenCodeComposerDocumentObservation? nativeObservation = null;
        var mentionArmed = false;
        var snapshots = 0;
        OpenCodeComposerEditorSync? richSync = null;
        richSync = new(() => f.Core.Snapshot, () => nativeDocument.RawText, _ => throw new InvalidOperationException("document adapter required"),
            () => false, (token, text, carry) => f.Core.TryApplyDocumentObservation(token, richSync!.SubmittedObservation!, carry),
            () => nativeObservation, snapshot =>
            {
                snapshots++;
                if (richSync?.IsWriting == true) mentionArmed = false;
                nativeDocument = snapshot.Document;
            });
        var typed = nativeDocument.Replace(0, 0, "@");
        nativeObservation = new(nativeDocument, typed, new(1, 1));
        nativeDocument = typed; // RichEdit publishes the new model BEFORE DocumentChanging.
        richSync.OnTextChanging();
        mentionArmed = true;
        Check(richSync.Flush() == OpenCodeComposerInputState.Clean, "RichEdit typed @ receipt flushes Clean before trigger evaluation");
        richSync.Reconcile(); // Identical ACK snapshot, previously disarmed @ unconditionally in the view.
        Check(snapshots > 0 && mentionArmed && OpenCodeComposerCharTriggers.FindMention(nativeDocument.RawText, 1).Present,
            "ACK-only RichEdit snapshot delivery preserves the typed @ arm through Reconcile");
        richSync.WriteSnapshot(f.Core.Snapshot);
        Check(!mentionArmed, "actual guarded snapshot writes never manufacture a mention trigger");
        var viewSource = File.ReadAllText(Path.Combine(SplashRepo(), "src/FluentCode/Pages/OpenCode/OpenCodeComposerView.cs"));
        Check(viewSource.Contains("if (_sync?.IsWriting == true) _mentionArmed = false;", StringComparison.Ordinal),
            "production rich snapshot callback disarms only application writes, not identical ACK delivery");
        Check(viewSource.Contains("editor.NativeLayoutReady += NotifyEditorTextChanged;", StringComparison.Ordinal)
            && viewSource.Contains("if (_mentionArmed && _editor?.NativeLayoutPending == true) return;", StringComparison.Ordinal),
            "model-staged @ intent waits for native paint readiness without losing its user-edit arm");
        var pointerSource = File.ReadAllText(Path.Combine(SplashRepo(), "src/FluentCode/Pages/OpenCode/OpenCodeComposerEditor.Pointer.cs"));
        Check(pointerSource.Contains("AddHandler(PointerPressedEvent, new PointerEventHandler(OnChipPointerPressed), true)")
            && pointerSource.Contains("AddHandler(DoubleTappedEvent, new DoubleTappedEventHandler(OnChipDoubleTapped), true)"),
            "chip pointer and double-tap guards also handle native-consumed events");
        Check(pointerSource.Contains("if (_composing || _writing != 0) return;") && pointerSource.Contains("SetPointerSelection(edge, edge);")
            && pointerSource.Contains("_chipPointerAnchor") && !pointerSource.Contains("SelectionChanged +="),
            "pointer-only caret/range control respects composition and leaves keyboard selection extension alone");
        Check(pointerSource.Contains("QueueNativeRender(); // Canonical model projection")
            && viewSource.Contains("editor.AddHandler(PointerReleasedEvent, new PointerEventHandler(OnChipPointerReleased), true)"),
            "extent repair uses guarded projection while existing Ctrl-link release behavior stays connected");
        var triggerFixture = File.ReadAllText(Path.Combine(SplashRepo(), "tests/richedit-prototype/ProductionAdapterTriggers.cs"));
        Check(triggerFixture.Contains("BindingFlags Constructors = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;")
            && triggerFixture.Contains("Activator.CreateInstance(type, Constructors"), "offline native fixture constructor audit excludes static initializers");
        f.Text("");
        f.Handler.Send = (_, _) => Task.FromResult(new System.Net.Http.HttpResponseMessage(HttpStatusCode.NoContent));
        await f.Client.ExecuteSessionShellAsync("ses_test", "printf '你好'", CancellationToken.None);
        Check(f.Handler.LastBody is not null && System.Text.Json.JsonDocument.Parse(f.Handler.LastBody).RootElement.EnumerateObject().Count() == 1
            && System.Text.Json.JsonDocument.Parse(f.Handler.LastBody).RootElement.GetProperty("command").GetString() == "printf '你好'", "shell sends only official command body");
        string? shellUri = null;
        f.Handler.Send = (r, _) => { shellUri = r.RequestUri!.AbsolutePath; return Task.FromResult(new System.Net.Http.HttpResponseMessage(HttpStatusCode.NoContent)); };
        await f.Client.ExecuteSessionShellAsync("ses/escaped", "pwd");
        Check(shellUri == "/api/session/ses%2Fescaped/shell", "shell uses escaped official session endpoint, never prompt or global shell");
        f.Handler.Send = (_, _) => Task.FromResult(Json("{}"));
        try { await f.Client.ExecuteSessionShellAsync("ses_test", "pwd"); Check(false, "shell rejects non-204"); }
        catch (FluentCode.Services.OpenCode.OpenCodeProtocolException) { Check(true, "shell requires actual 204"); }
        f.Handler.Send = (_, _) => Task.FromResult(new System.Net.Http.HttpResponseMessage(HttpStatusCode.NotFound));
        try { await f.Client.ExecuteSessionShellAsync("ses_test", "pwd"); Check(false, "shell rejects 404"); }
        catch (FluentCode.Services.OpenCode.OpenCodeApiException e) { Check(e.StatusCode == 404, "shell reports real HTTP error"); }
        var uris = new System.Collections.Generic.List<string>();
        f.Handler.Send = (r, _) =>
        {
            uris.Add(Uri.UnescapeDataString(r.RequestUri!.AbsoluteUri));
            return Task.FromResult(Json(r.RequestUri.AbsolutePath.EndsWith("/agent")
                ? """{"location":{"directory":"/repo"},"data":[{"id":"explorer","name":"Explore","request":{},"mode":"subagent","hidden":false,"color":"#A1B2C3","permissions":[]},{"id":"hidden","name":"Hidden","request":{},"mode":"subagent","hidden":true,"permissions":[]},{"id":"primary","name":"Primary","request":{},"mode":"primary","hidden":false,"permissions":[]},{"id":"all","name":"All","request":{},"mode":"all","hidden":false,"permissions":[]}]}"""
                : """{"location":{"directory":"/repo"},"data":[{"id":"review","name":"Review","path":"/repo/SKILL.md","content":"private skill content","description":"Review changes"}]}"""));
        };
        var found = await OpenCodeComposerMentions.SearchAsync(f.Client, "/repo", "", CancellationToken.None);
        Check(uris.Count == 2 && uris.Any(u => u.Contains("/api/agent?")) && uris.Any(u => u.Contains("/api/skill?"))
            && uris.All(u => u.Contains("location[directory]=/repo") && !u.Contains("/fs/")), "official agent and skill endpoints with exact deepObject directory; no filesystem");
        Check(found.Count == 3 && found[0].Id == "explorer" && found[1].Id == "all" && found[2].IsSkill, "visible subagent/all agents plus skills, never hidden or primary");
        Check(found[0].Color == "#A1B2C3" && found[1].Color is null && found[2].Color is null, "agent rows carry the runtime colour for the picker-identical icon; skills none");
        var filtered = await OpenCodeComposerMentions.SearchAsync(f.Client, "/repo", "REVIEW", CancellationToken.None);
        Check(filtered.Count == 1 && filtered[0].Id == "review" && filtered[0].IsSkill, "case-insensitive context filtering");
        uris.Clear();
        var scoped = await OpenCodeComposerMentions.SearchAsync(f.Client, "/repo", "", CancellationToken.None, "primary");
        Check(uris.Count == 2 && uris.All(u => u.Contains("location[directory]=/repo") && !u.Contains("/fs/"))
            && scoped.Select(c => (c.Id, c.IsSkill)).SequenceEqual(found.Select(c => (c.Id, c.IsSkill))),
            "primary-scoped lookup retains exact active directory for both catalogs");

        var queries = new OpenCodeComposerMentionQueries();
        var oldStarted = new TaskCompletionSource<CancellationToken>();
        var releaseOld = new TaskCompletionSource();
        var old = queries.QueryAsync(async (_, ct) => { oldStarted.SetResult(ct); await releaseOld.Task; return found; }, "old");
        var oldToken = await oldStarted.Task;
        var latest = await queries.QueryAsync((_, _) => Task.FromResult(found), "new");
        Check(oldToken.IsCancellationRequested && latest is not null && queries.IsCurrent(latest), "superseded backend request canceled");
        releaseOld.SetResult();
        Check(await old is null, "stale result rejected even if backend ignores cancellation");
        var debouncedCalls = 0;
        var debounced = queries.QueryAsync((_, _) => { debouncedCalls++; return Task.FromResult(found); }, "typing");
        queries.Cancel();
        Check(await debounced is null && debouncedCalls == 0, "debounce canceled before network request");
        Check(latest is not null && !queries.IsCurrent(latest), "close invalidates result queued for dispatcher");
        f.Handler.Send = (_, _) => Task.FromResult(Json("{\"location\":{\"directory\":\"/repo\"},\"data\":[]}"));
        var empty = await queries.QueryAsync((q, ct) => OpenCodeComposerMentions.SearchAsync(f.Client, "/repo", q, ct), "nothing");
        Check(empty is { Rows.Count: 0, Error: null }, "honest empty backend result");
        f.Handler.Send = (_, _) => Task.FromResult(new System.Net.Http.HttpResponseMessage(HttpStatusCode.InternalServerError));
        var error = await queries.QueryAsync((q, ct) => OpenCodeComposerMentions.SearchAsync(f.Client, "/repo", q, ct), "error");
        Check(error is { Rows.Count: 0, Error: not null } && error.Error.Contains("不可用"), "honest backend error, no fabricated rows or exception payload disclosure");
        f.Handler.Send = (_, _) => Task.FromResult(Json("{\"data\":[]}"));
        var malformed = await queries.QueryAsync((q, ct) => OpenCodeComposerMentions.SearchAsync(f.Client, "/repo", q, ct), "malformed");
        Check(malformed is { Rows.Count: 0, Error: not null }, "malformed endpoint shape becomes error");
        var repo = SplashRepo();
        var view = File.ReadAllText(Path.Combine(repo, "src/FluentCode/Pages/OpenCode/OpenCodeComposerView.cs"));
        var page = File.ReadAllText(Path.Combine(repo, "src/FluentCode/Pages/OpenCodePage.Composer.cs"));
        var shellPage = File.ReadAllText(Path.Combine(repo, "src/FluentCode/Pages/OpenCodePage.ShellComposer.cs"));
        var blankPage = File.ReadAllText(Path.Combine(repo, "src/FluentCode/Pages/OpenCodePage.NewSessionTab.cs"));
        Check(page.IndexOf("TrySubmitShell(delivery, ref shellHandled)", StringComparison.Ordinal) < page.IndexOf("if (TryHandleSideQuestionSubmission(snapshot))", StringComparison.Ordinal)
            && shellPage.Contains("delivery == OpenCodeDeliveryModes.Queue") && !shellPage.Contains("SendPromptAsync("), "shell intercepted before all normal submission and queue routes");
        Check(shellPage.Contains("Composer.PreviewCharacterReceived +=") && shellPage.Contains("Composer.SelectionStart != 0") && shellPage.Contains("e.Handled = true;")
            && !shellPage.Contains("BeforeTextChanging") && !shellPage.Contains("\n        Composer.Text =")
            && shellPage.Contains("ComposerNormalSurface.Opacity = 0;") && shellPage.Contains("ComposerNormalSurface.IsEnabled = false;")
             && !shellPage.Contains("ComposerInputLayout.Visibility ="), "bang canceled before ledger; terminal hides and disables normal controls while retaining their measured layout and draft");
        var editorSource = File.ReadAllText(Path.Combine(repo, "src/FluentCode/Pages/OpenCode/OpenCodeComposerEditor.cs"));
        Check(editorSource.Contains("protected override void OnCharacterReceived(CharacterReceivedRoutedEventArgs args)")
            && editorSource.IndexOf("PreviewCharacterReceived?.Invoke(args)", StringComparison.Ordinal) < editorSource.IndexOf("base.OnCharacterReceived(args)", StringComparison.Ordinal),
            "shell character preview precedes the RichEdit class handler, rather than observing an already consumed event");
        Check(shellPage.Contains("CreateSessionAndSubmitAsync(_composerController!.Snapshot.Token, _shellComposer.Text)")
            && blankPage.Contains("if (shellCommand is not null) OnCreatedShellSubmit(shellCommand);"), "blank shell uses existing configured creation and exact handoff, never normal prompt");
        Check(view.Contains("foreach (var entry in OpenCodeComposerPlusMenu.Entries)") && view.Contains("new MenuFlyoutSeparator()"), "view uses tested menu definition and native divider");
        Check(new[] { "_discardItem", "_discardSeparator", "_statusDiscardButton", "_discardFlyout", "BuildDiscardFlyout", "丢弃草稿", "丢弃这份草稿" }
            .All(removed => !view.Contains(removed)), "DD1 no discard entry or confirmation remains in the + menu or draft/recovery status");
        Check(!view.Contains("DiscardRequested") && !page.Contains("DiscardRequested") && !view.Contains("offerDiscard"),
            "DD1 discard-only event, page subscription and status offer wiring removed");
        // The fifth argument scopes agents; client and directory still come from the captured active binding.
        Check(page.Contains("_composerView.MentionSearchProvider = ComposerMentionSearch;")
            && page.Contains("OpenCodeComposerMentions.SearchAsync(binding.Client, slot.Directory, query, ct, ComposerMentionAgentId())"),
            "real provider wired to active binding directory");
        Check(view.Contains("_attachItem.Click += (_, _) => RequestPick();") && page.Contains("_composerView.PickRequested += (_, e) => _ = PickComposerFilesAsync(e.Token);"), "existing attachment picker handoff intact");
        Check(view.Contains("没有匹配的 agent 或 skill") && view.Contains("result.Error") && view.Contains("_mentionQueries.IsCurrent(result)"), "view exposes empty/error and rejects queued stale results");
        Check(view.Contains("trigger != _mentionTrigger") && view.Contains("_mentionArmed = false;"), "acceptance requires exact query and application writes disarm triggers");
        f.Handler.Send = (_, _) => Task.FromResult(Json(Receipt));
        var referenceText = "Inspect @explorer @review ";
        f.Text(referenceText);
        Check(f.Core.TryAddContext(f.Core.Snapshot.Token, "explorer", false, 8)
            && f.Core.TryAddContext(f.Core.Snapshot.Token, "review", true, 18), "chosen contexts retained under exact draft token");
        var basis = f.Core.CaptureDraft(f.Core.Snapshot.Token)!;
        Check(basis.Contexts.Count == 2 && f.Core.Snapshot.IsBoundDraft, "mention draft binds to source and captures both typed identities");
        var submitted = await f.Client.SendPromptGuardedAsync("ses_test", basis.Text, null, send => { send(); return true; }, CancellationToken.None, contexts: basis.Contexts);
        using var body = System.Text.Json.JsonDocument.Parse(f.Handler.LastBody!);
        Check(submitted.Id == body.RootElement.GetProperty("id").GetString()
            && body.RootElement.GetProperty("agents")[0].GetProperty("name").GetString() == "explorer"
            && body.RootElement.GetProperty("skills")[0].GetProperty("id").GetString() == "review"
            && body.RootElement.GetProperty("agents")[0].GetProperty("mention").GetProperty("start").GetInt32() == 8
            && !body.RootElement.TryGetProperty("files", out _), "prompt sends official agent name + skill id mention attachments, no file upload or eager skill activation");
        Check(f.Core.TryReplaceDocument(f.Core.Snapshot.Token, 0, 0, "Prefix "), "explicit insertion before mention tokens");
        Check(f.Core.CaptureDraft(f.Core.Snapshot.Token)!.Contexts[0].Start == 15, "edit before context moves mention span");
        var firstMention = f.Core.Snapshot.Document.Objects.First();
        Check(f.Core.TryReplaceDocument(f.Core.Snapshot.Token, firstMention.Position, 1, "@changed"), "explicit replacement of a mention converts only that token to text");
        Check(f.Core.CaptureDraft(f.Core.Snapshot.Token)!.Contexts is { Count: 1 } remaining && remaining[0].IsSkill, "editing a mention removes its typed part, preserves other contexts");
        var key = Key(f, Guid.NewGuid(), "/repo");
        var retained = Capture(f);
        Activate(f, key, f.Core.CreateEmptySlotData());
        Check(f.Core.CaptureDraft(f.Core.Snapshot.Token)!.Contexts.Count == 0, "other slot never inherits context parts");
        Activate(f, key, retained);
        Check(f.Core.CaptureDraft(f.Core.Snapshot.Token)!.Contexts is { Count: 1 } restored && restored[0].Id == "review", "slot restoration preserves context identity and span");
        f.Core.DiscardDraft(f.Core.Snapshot.Token);
        Check(f.Core.CaptureDraft(f.Core.Snapshot.Token)!.Contexts.Count == 0, "discard clears contexts");
        // Atomic delete + Undo (editor-level: SelectedText removal, then native Undo restores the identical text).
        f.Text("Prefix Inspect @changed @review @explorer ");
        Check(f.Core.TryAddContext(f.Core.Snapshot.Token, "review", true, 24) && f.Core.TryAddContext(f.Core.Snapshot.Token, "explorer", false, 32) && f.Core.Snapshot.Mentions.Count == 2
            && f.Core.Snapshot.Mentions.Any(m => m.Id == "explorer" && m.Start == 32), "snapshot exposes the exact chosen mention spans for the chip layer");
        var beforeDelete = f.Core.Snapshot.Text;
        var token = f.Core.Snapshot.Mentions.Single(mention => mention.Id == "explorer");
        var nativeDelete = f.Core.Snapshot.Document.NativeOffset(token.Start);
        Check(f.Core.TryReplaceDocument(f.Core.Snapshot.Token, nativeDelete, 1, ""), "native one-character token deletion is an explicit model transaction");
        Check(f.Core.Snapshot.Text == "Prefix Inspect @changed @review  " && f.Core.Snapshot.Mentions.Count == 1,
            "one Backspace removes all of @explorer and its sent agent part; the other mention keeps its span");
        Check(f.Core.TryUndoDocument(f.Core.Snapshot.Token) && f.Core.Snapshot.Text == beforeDelete
            && f.Core.CaptureDraft(f.Core.Snapshot.Token)!.Contexts.Count == 2,
            "model undo restores both exact mention identities without re-binding labels");
        Check(!view.Contains("_deletedMention") && !view.Contains("TryDeleteMentionToken") && !view.Contains("SnapChipCaret")
            && view.Contains("editor.StageDocument(next,") && view.Contains("ModelUndoRequested")
            && page.Contains("TryUndoDocument") && page.Contains("TryApplyDocumentObservation"),
            "native one-character chip movement/deletion is untouched; model history and explicit observations replace text-guess restoration");
        Console.WriteLine($"PASS: B7 {checks - before} menu/trigger/context/cancellation/empty/error/wiring assertions; synthetic HTTP, no native UI execution.");
    }
}
