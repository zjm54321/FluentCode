using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using FluentCode.Pages.OpenCode;
using FluentCode.Services.OpenCode;

// Image job notice + image tool row + the tools that had no presentation. Shapes are the stored samples in
// /tmp/opencode/r20/tool-shapes.md and image/notice.ts at the installed server version; nothing here is invented.
internal static partial class Program
{
    private const string ImageJob = "image_1d49e1037001IWfZJ0kDXyKmr2";
    private const string ImageStem = "/tmp/opencode/kaiti/preview/gen/structure_b";
    private const string ImageModel = "openai/gpt-image-2.5-flare";
    private const string ImageDone = "Image request finished. Saved image: " + ImageStem + ".png (" + ImageModel + ").\nUse the read tool on this path to view the image.";

    private static OpenCodeMessage ImageNotice(string state = "completed", string? body = ImageDone, object? metadata = null,
        string type = "synthetic", string job = ImageJob) => new()
    {
        Id = "msg_image_notice", Type = type, Description = "Image generation", Time = new() { Created = 5 },
        Text = body is null ? null : "<image id=\"" + job + "\" state=\"" + state + "\">\n" + body + "\n</image>",
        Metadata = JsonSerializer.SerializeToElement(metadata ?? new { source = "experimental_image_generate", jobID = ImageJob, state, path = ImageStem }),
    };

    private static OpenCodeContentPart ToolPart(string name, object state) => new()
    {
        Id = "part_" + name, Type = "tool", Name = name, State = JsonSerializer.SerializeToElement(state),
    };

    private static OpenCodeContentPart ImageCall(string prompt = "Flat vector illustration\n\nScene: a calm underwater side view.",
        string[]? images = null, string status = "completed", bool launched = true) => ToolPart("experimental_image_generate", new
    {
        status,
        input = images is null ? (object)new { prompt, path = ImageStem + ".png" } : new { prompt, images, path = ImageStem + ".png" },
        content = new[] { new { type = "text", text = "Image job " + ImageJob + " started in the background with " + ImageModel
            + ". It will be saved as " + ImageStem + " with the extension of its real format (.png, .jpg, .webp or .gif); the notice gives the exact path. DO NOT sleep, poll or check for the file." } },
        metadata = launched ? (object)new { path = ImageStem, model = ImageModel, jobID = ImageJob, truncated = false } : new { truncated = false },
    });

    private static void ImageNoticeAndTool(string repo)
    {
        var before = _checks;
        Parity267(repo);
        CurrentBackgroundResults();

        // ---- notice: recognised by metadata, never by text ----
        Check(OpenCodeStepRunPresentation.TryReadAsyncCompletion(ImageNotice(), out var done)
            && done.Kind == OpenCodeAsyncCompletionKind.Image && done.Key == ImageJob && done.State == "completed"
            && done.ImagePath == ImageStem + ".png" && done.Model == ImageModel && done.IsSuccess, "image.notice-completed-from-metadata");
        var row = OpenCodeStepRunPresentation.DescribeAsyncCompletion(done);
        Check(row.Name == "图片生成（后台）" && row.Target == "structure_b.png" && row.Summary == "已完成 · gpt-image-2.5-flare"
            && row.Status == OpenCodeToolRowStatus.Completed && row.ImagePath == ImageStem + ".png"
            && row.GlyphOverride == OpenCodeStepRunPresentation.ImageGlyph && row.LinkText is null, "image.notice-row-plain-chinese-with-picture");
        Check(row.DetailText is null && !row.DetailMarkdown, "image.notice-instruction-to-the-model-is-not-shown");
        var shown = row.AccessibleName + row.DetailTitle + string.Join("|", row.Properties.Select(p => p.Key + "=" + p.Value));
        Check(!shown.Contains("<image", StringComparison.Ordinal) && !shown.Contains("Use the read tool", StringComparison.Ordinal)
            && !shown.Contains("Image request finished", StringComparison.Ordinal), "image.notice-no-raw-markup-anywhere");
        Check(row.Properties.Select(p => p.Key).SequenceEqual(new[] { "文件", "模型", "状态", "任务 id" })
            && row.Properties[0].Value == ImageStem + ".png" && row.Properties[1].Value == ImageModel && row.Properties[3].Value == ImageJob,
            "image.notice-detail-facts");

        // Wrong / missing metadata: the same text stays an ordinary message.
        foreach (var plain in new[]
        {
            ImageNotice(metadata: new { source = "other", jobID = ImageJob, state = "completed", path = ImageStem }),
            ImageNotice(metadata: new { jobID = ImageJob, state = "completed", path = ImageStem }),
            ImageNotice(metadata: new { source = "experimental_image_generate", state = "completed", path = ImageStem }),
            ImageNotice(metadata: new { source = "experimental_image_generate", jobID = ImageJob, path = ImageStem }),
            ImageNotice(metadata: new { source = "experimental_image_generate", jobID = "", state = "completed" }),
            ImageNotice(metadata: new { source = "Experimental_Image_Generate", jobID = ImageJob, state = "completed" }),
            ImageNotice() with { Metadata = null },
            ImageNotice(type: "user"),
            ImageNotice(type: "assistant"),
        })
            Check(!OpenCodeStepRunPresentation.TryReadAsyncCompletion(plain, out _), "image.text-without-matching-metadata-stays-a-plain-message");

        // Path line that does not parse: notice without a picture, never a guessed extension.
        foreach (var body in new[]
        {
            "Image request finished. Saved image: " + ImageStem + " (" + ImageModel + ").",                     // no extension
            "Image request finished. Saved image: " + ImageStem + ".bmp (" + ImageModel + ").",                 // not one of the four
            "Image request finished. Saved image: " + ImageStem + ".PNG (" + ImageModel + ").",
            "Image request finished. Saved image: relative/structure_b.png (" + ImageModel + ").",              // not absolute
            "Image request finished. Saved image: /tmp/other/structure_b.png (" + ImageModel + ").",            // disagrees with metadata.path
            "Image request finished. Saved image: " + ImageStem + "2.png (" + ImageModel + ").",
            "Image request finished. Saved image: " + ImageStem + ".png",                                       // no model
            "Image request finished. Saved image: " + ImageStem + ".png (" + ImageModel + ")",
            "Image request finished.  Saved image: " + ImageStem + ".png (" + ImageModel + ").",
            "Saved image: " + ImageStem + ".png (" + ImageModel + ").",
            "Note\nImage request finished. Saved image: " + ImageStem + ".png (" + ImageModel + ").",           // not the first line
            "Image request finished. Saved image: " + ImageStem + "\t.png (" + ImageModel + ").",
            "",
        })
        {
            Check(OpenCodeStepRunPresentation.TryReadAsyncCompletion(ImageNotice(body: body), out var unparsed)
                && unparsed.Kind == OpenCodeAsyncCompletionKind.Image && unparsed.ImagePath is null && unparsed.Model is null, "image.unparsed-path-line-has-no-picture");
            var plainRow = OpenCodeStepRunPresentation.DescribeAsyncCompletion(unparsed);
            Check(plainRow.ImagePath is null && plainRow.Summary == "已完成" && plainRow.Target == "structure_b"
                && plainRow.Status == OpenCodeToolRowStatus.Completed && plainRow.DetailText == (body.Length == 0 ? null : body.Trim())
                && !plainRow.DetailMarkdown, "image.unparsed-notice-still-shows-with-the-servers-text");
        }
        Check(OpenCodeStepRunPresentation.TryReadAsyncCompletion(ImageNotice(job: "image_other"), out var otherId) && otherId.ImagePath is null,
            "image.wrapper-id-must-match-metadata-job");
        Check(OpenCodeStepRunPresentation.TryReadAsyncCompletion(ImageNotice() with { Text = ImageDone }, out var bare) && bare.ImagePath is null
            && OpenCodeStepRunPresentation.DescribeAsyncCompletion(bare).DetailText is null, "image.text-outside-the-wrapper-is-not-read");
        Check(OpenCodeStepRunPresentation.TryReadAsyncCompletion(ImageNotice(body: null), out var noText) && noText.ImagePath is null, "image.missing-text-still-a-notice");
        foreach (var (extension, ok) in new[] { (".png", true), (".jpg", true), (".webp", true), (".gif", true), (".jpeg", false), (".svg", false), ("", false) })
            Check(OpenCodeStepRunPresentation.TryParseSavedImage("Image request finished. Saved image: /a/b" + extension + " (p/m).", out var parsedPath, out var parsedModel) == ok
                && (!ok || parsedPath == "/a/b" + extension && parsedModel == "p/m"), "image.saved-line-extension " + extension);
        Check(OpenCodeStepRunPresentation.TryParseSavedImage("Image request finished. Saved image: C:\\out\\a (1).png (p/m#hd).", out var windowsPath, out var variant)
            && windowsPath == "C:\\out\\a (1).png" && variant == "p/m#hd", "image.saved-line-windows-path-with-parentheses");
        Check(!OpenCodeStepRunPresentation.TryParseSavedImage("Image request finished. Saved image: /a/.png (p/m).", out _, out _)
            && !OpenCodeStepRunPresentation.TryParseSavedImage("Image request finished. Saved image: /a/b.png (p m).", out _, out _)
            && !OpenCodeStepRunPresentation.TryParseSavedImage(null, out _, out _), "image.saved-line-rejects-empty-name-and-spaced-model");

        // Other states (image/notice.ts): error and cancelled, with the server's own sentence shown as plain text.
        var failure = "Image request failed for " + ImageStem + ": upstream returned 429 **rate limited** <b>now</b>";
        Check(OpenCodeStepRunPresentation.TryReadAsyncCompletion(ImageNotice("error", failure), out var failed) && failed.IsFailure && failed.ImagePath is null, "image.error-state");
        var failedRow = OpenCodeStepRunPresentation.DescribeAsyncCompletion(failed);
        Check(failedRow.Status == OpenCodeToolRowStatus.Error && failedRow.Summary == "失败" && failedRow.Target == "structure_b"
            && failedRow.DetailText == failure && !failedRow.DetailMarkdown && failedRow.ImagePath is null, "image.error-row-shows-server-words-as-plain-text");
        var fallback = "Image request failed for " + ImageStem + ".";
        Check(OpenCodeStepRunPresentation.TryReadAsyncCompletion(ImageNotice("error", fallback), out var failedFallback)
            && OpenCodeStepRunPresentation.DescribeAsyncCompletion(failedFallback) is { Summary: "失败", Status: OpenCodeToolRowStatus.Error } fallbackRow
            && fallbackRow.DetailText == fallback, "image.error-fallback-body");
        var cancelledBody = "Image request for " + ImageStem + " was cancelled.";
        Check(OpenCodeStepRunPresentation.TryReadAsyncCompletion(ImageNotice("cancelled", cancelledBody), out var cancelled)
            && OpenCodeStepRunPresentation.DescribeAsyncCompletion(cancelled) is { Summary: "已取消", Status: OpenCodeToolRowStatus.Cancelled } cancelledRow
            && cancelledRow.DetailText == cancelledBody && cancelledRow.ImagePath is null && cancelled.IsCancelled && !failed.IsCancelled
            && !cancelledRow.AccessibleName.Contains("失败", StringComparison.Ordinal), "image.cancelled-notice-is-neutral-not-a-failure");
        // The decision is read from metadata.state. Cancellation wording under another state changes nothing.
        Check(OpenCodeStepRunPresentation.TryReadAsyncCompletion(ImageNotice("error", cancelledBody), out var saysCancelled)
            && OpenCodeStepRunPresentation.DescribeAsyncCompletion(saysCancelled) is { Status: OpenCodeToolRowStatus.Error, Summary: "失败" }
            && OpenCodeStepRunPresentation.TryReadAsyncCompletion(ImageNotice("canceled", failure), out var oneL)
            && OpenCodeStepRunPresentation.DescribeAsyncCompletion(oneL) is { Status: OpenCodeToolRowStatus.Cancelled, Summary: "已取消" },
            "image.cancelled-comes-from-the-structured-state-not-the-wording");
        var failureChrome = OpenCodeToolRowChrome.For(OpenCodeToolRowStatus.Error);
        var cancelledChrome = OpenCodeToolRowChrome.For(OpenCodeToolRowStatus.Cancelled);
        Check(cancelledChrome is { IsFailure: false, BackgroundKey: null, BorderKey: null, BorderThickness: 0, FailureLabel: null, ShowsStatusIcon: false,
                TextKey: "TextFillColorSecondaryBrush", KindIconKey: "TextFillColorTertiaryBrush" }
            && cancelledChrome.ComposeSummary("已取消") == "已取消" && ReferenceEquals(cancelledChrome, OpenCodeToolRowChrome.For(OpenCodeToolRowStatus.Cancelled, escalation: true))
            && OpenCodeProcessedSummaryStyle.RowIconKey(OpenCodeToolRowStatus.Cancelled, cancelledChrome) == "TextFillColorTertiaryBrush"
            && failureChrome is { IsFailure: true, TextKey: OpenCodeToolRowChrome.CriticalKey, FailureLabel: "失败" }
            && !cancelledChrome.TextKey!.Contains("Critical", StringComparison.Ordinal) && !cancelledChrome.KindIconKey.Contains("Critical", StringComparison.Ordinal),
            "image.cancelled-chrome-is-grey-with-no-tint-border-label-or-status-glyph");
        Check(failureChrome.ComposeSummary(failedRow.Summary) == "失败" && failureChrome.ComposeSummary("失败 · 退出码 1") == "失败 · 退出码 1"
            && failureChrome.ComposeSummary("超时") == "失败 · 超时" && failureChrome.ComposeSummary("") == "失败" && failureChrome.ComposeSummary("出错") == "失败"
            && failureChrome.ComposeSummary("后台失败") == "失败 · 后台失败" && OpenCodeToolRowChrome.For(OpenCodeToolRowStatus.Completed).ComposeSummary("失败") == "失败",
            "image.failed-notice-row-does-not-repeat-the-failure-word");
        // A state that claims completion wording but is not "completed" never yields a picture.
        Check(OpenCodeStepRunPresentation.TryReadAsyncCompletion(ImageNotice("error", ImageDone), out var lying) && lying.ImagePath is null
            && OpenCodeStepRunPresentation.DescribeAsyncCompletion(lying) is { Status: OpenCodeToolRowStatus.Error, ImagePath: null }, "image.picture-only-when-completed");
        Check(OpenCodeStepRunPresentation.TryReadAsyncCompletion(ImageNotice("running", "still going"), out var running)
            && OpenCodeStepRunPresentation.DescribeAsyncCompletion(running) is { Status: OpenCodeToolRowStatus.Running, Summary: "后台运行中" }, "image.running-state-uses-family-words");
        Check(OpenCodeStepRunPresentation.TryReadAsyncCompletion(ImageNotice("paused", "x"), out var odd)
            && OpenCodeStepRunPresentation.DescribeAsyncCompletion(odd) is { Status: OpenCodeToolRowStatus.Unknown, Summary: "paused" }, "image.unknown-state-shown-as-sent");

        // ---- tool row ----
        Check(OpenCodeToolRowPresentation.Classify(" Experimental_Image_Generate ") == OpenCodeToolKind.Image
            && OpenCodeToolRowPresentation.DisplayName("experimental_image_generate") == "生成图片"
            && OpenCodeToolPartViewGlyph(OpenCodeToolKind.Image, repo), "image.tool-kind-name-glyph");
        var launched = OpenCodeToolRowPresentation.Build(ImageCall());
        Check(launched.Name == "生成图片" && launched.Kind == OpenCodeToolKind.Image && launched.Target == "structure_b.png · Flat vector illustration"
            && launched.Summary == "已在后台开始 · gpt-image-2.5-flare" && launched.Status == OpenCodeToolRowStatus.Unknown
            && launched.StatusText == "已在后台开始，等待完成通知" && launched.IsBackground && launched.RawToolLabel.Length == 0
            && launched.DurationText.Length == 0 && launched.ResultImagePath is null, "image.tool-row-launched-is-not-done");
        Check(launched.OutputText is null && launched.RawOutputText!.StartsWith("Image job " + ImageJob, StringComparison.Ordinal)
            && launched.OutputProperties.Single() is { Key: "结果" } pending && !pending.Value.Contains("DO NOT", StringComparison.Ordinal)
            && !launched.AccessibleName.Contains("DO NOT", StringComparison.Ordinal), "image.tool-instruction-text-is-not-the-result-but-kept-raw");
        Check(launched.InputProperties.Select(p => p.Key).SequenceEqual(new[] { "提示词", "保存到", "模型", "任务 id" })
            && launched.InputProperties[0].Kind == OpenCodeToolPropertyKind.Block && launched.InputProperties[0].Value.Contains("Scene: a calm", StringComparison.Ordinal)
            && launched.InputProperties[2].Value == ImageModel && launched.InputProperties[3].Value == ImageJob, "image.tool-detail-facts");
        var edit = OpenCodeToolRowPresentation.Build(ImageCall(images: new[] { "/ref/a.png", "/ref/b.png" }));
        Check(edit.Name == "带参考图生成" && edit.InputProperties.Select(p => p.Key).SequenceEqual(new[] { "提示词", "参考图 1", "参考图 2", "保存到", "模型", "任务 id" })
            && edit.AccessibleName.StartsWith("带参考图生成 工具，", StringComparison.Ordinal) && OpenCodeToolRowPresentation.ImageWithReferencesName == "带参考图生成",
            "image.tool-with-reference-images-is-titled-as-the-user-worded-it");
        var oneReference = OpenCodeToolRowPresentation.Build(ImageCall(images: new[] { "/ref/a.png" }));
        Check(oneReference.Name == "带参考图生成" && oneReference.InputProperties.Select(p => p.Key).SequenceEqual(new[] { "提示词", "参考图", "保存到", "模型", "任务 id" }),
            "image.one-reference-image-has-the-same-title");
        Check(OpenCodeToolRowPresentation.Build(ImageCall(images: Array.Empty<string>())) is { Name: "生成图片" } noReference
            && noReference.AccessibleName.StartsWith("生成图片 工具，", StringComparison.Ordinal) && launched.AccessibleName.StartsWith("生成图片 工具，", StringComparison.Ordinal),
            "image.empty-images-is-plain-generation");
        // Every outcome keeps the same title; only a real failure adds its prefix.
        Check(OpenCodeToolRowPresentation.Build(ImageCall(images: new[] { "/ref/a.png" }), done).Name == "带参考图生成"
            && OpenCodeToolRowPresentation.Build(ImageCall(images: new[] { "/ref/a.png" }), cancelled).Name == "带参考图生成"
            && OpenCodeToolRowPresentation.Build(ImageCall(images: new[] { "/ref/a.png" }), failed).Name == "失败 · 带参考图生成",
            "image.reference-title-holds-for-finished-cancelled-and-failed");

        var markup = "<image id=\"x\" state=\"completed\">**bold** [link](http://evil) `code`\r\n</image><script>alert(1)</script>\n# heading";
        var marked = OpenCodeToolRowPresentation.Build(ImageCall(prompt: markup));
        Check(marked.Target == "structure_b.png · <image id=\"x\" state=\"completed\">**bold** [link](http://evil) `code`"
            && !marked.Target.Contains('\n') && !marked.Target.Contains('\r') && marked.InputProperties[0].Value == markup
            && marked.Kind == OpenCodeToolKind.Image && marked.ResultImagePath is null, "image.prompt-markup-stays-literal-one-line");
        var longPrompt = OpenCodeToolRowPresentation.Build(ImageCall(prompt: new string('长', 400)));
        Check(longPrompt.Target == "structure_b.png · " + new string('长', 120) + "…", "image.prompt-target-is-bounded");

        var finished = OpenCodeToolRowPresentation.Build(ImageCall(), done);
        Check(finished.Status == OpenCodeToolRowStatus.Completed && finished.Summary == "后台已完成 · gpt-image-2.5-flare"
            && finished.ResultImagePath == ImageStem + ".png" && finished.OutputProperties.Count == 0 && finished.OutputText is null
            && finished.InputProperties.First(p => p.Key == "保存到").Value == ImageStem + ".png", "image.tool-row-shows-the-finished-picture");
        var failedCall = OpenCodeToolRowPresentation.Build(ImageCall(), failed);
        Check(failedCall.Status == OpenCodeToolRowStatus.Error && failedCall.Name == "失败 · 生成图片" && failedCall.Summary.Length == 0
            && failedCall.ErrorText == failure && failedCall.ResultImagePath is null, "image.tool-row-failed-shows-server-reason");
        var cancelledCall = OpenCodeToolRowPresentation.Build(ImageCall(), cancelled);
        Check(cancelledCall.Status == OpenCodeToolRowStatus.Cancelled && cancelledCall.Name == "生成图片" && cancelledCall.Summary == "已取消"
            && cancelledCall.StatusText == "已取消" && cancelledCall.ErrorText is null && cancelledCall.ResultImagePath is null && !cancelledCall.IsActive
            && cancelledCall.IsBackground, "image.tool-row-cancelled-is-neutral");
        Check(cancelledCall.AccessibleName == "生成图片 工具，已取消，structure_b.png · Flat vector illustration"
            && cancelledCall.OutputProperties.Single() is { Key: "结果", Value: "已取消，没有生成图片。" }
            && !OpenCodeToolRowChrome.For(cancelledCall.Status).IsFailure && OpenCodeToolRowChrome.For(failedCall.Status).IsFailure,
            "image.tool-row-cancelled-says-it-once-and-never-says-failed");
        Check(OpenCodeToolRowPresentation.BuildGroupSummary(new[] { cancelledCall }) is { ErrorCount: 0, SuccessCount: 0, ActiveCount: 0 } calmGroup
            && !calmGroup.AccessibleName.Contains("出错", StringComparison.Ordinal)
            && OpenCodeToolRowPresentation.BuildGroupSummary(new[] { failedCall }).ErrorCount == 1, "image.cancelled-is-not-counted-as-an-error");
        // The user stopped the turn while the call was still in flight: the stored error type says so.
        var stopped = OpenCodeToolRowPresentation.Build(ToolPart("experimental_image_generate", new
            { status = "error", input = new { prompt = "x" }, error = new { type = "aborted", message = "Tool execution interrupted: experimental_image_generate" } }));
        Check(stopped.Status == OpenCodeToolRowStatus.Cancelled && stopped.Name == "生成图片" && stopped.Summary == "已取消" && stopped.ErrorText is null
            && stopped.AccessibleName == "生成图片 工具，已取消，x" && stopped.OutputProperties.Single().Value == "已取消，没有生成图片。", "image.tool-call-stopped-by-the-user-is-cancelled");
        var stoppedRead = OpenCodeToolRowPresentation.Build(ToolPart("read", new
            { status = "error", input = new { filePath = "/a/b.txt" }, error = new { type = "aborted", message = "Tool execution interrupted: read" } }));
        Check(stoppedRead.Status == OpenCodeToolRowStatus.Error && stoppedRead.Name.StartsWith("失败 · ", StringComparison.Ordinal), "image.other-tools-keep-their-interrupted-failure-row");

        // ---- the same neutral row for every background job that reports "cancelled" (shared code) ----
        OpenCodeAsyncCompletion Job(OpenCodeAsyncCompletionKind jobKind, string state, int? exit = null)
            => new(jobKind, "job_1", state, "sleep 60", exit, "body", jobKind == OpenCodeAsyncCompletionKind.Subagent ? "ses_child" : null, null);
        var shellCall = ToolPart("shell", new { status = "completed", input = new { command = "sleep 60", background = true }, metadata = new { background = true } });
        var shellCancelled = OpenCodeToolRowPresentation.Build(shellCall, Job(OpenCodeAsyncCompletionKind.Shell, "cancelled", 130));
        Check(shellCancelled.Status == OpenCodeToolRowStatus.Cancelled && shellCancelled.Summary == "已取消 · 退出码 130" && shellCancelled.ErrorText is null
            && !shellCancelled.Name.Contains("失败", StringComparison.Ordinal) && shellCancelled.StatusText == "已取消", "cancelled.background-shell-row-is-neutral");
        Check(OpenCodeToolRowPresentation.Build(shellCall, Job(OpenCodeAsyncCompletionKind.Shell, "killed", 137)) is { Status: OpenCodeToolRowStatus.Error } shellKilled
            && shellKilled.Name.StartsWith("失败 · ", StringComparison.Ordinal), "cancelled.killed-shell-is-still-a-failure");
        Check(OpenCodeStepRunPresentation.DescribeAsyncCompletion(Job(OpenCodeAsyncCompletionKind.Shell, "cancelled")) is { Status: OpenCodeToolRowStatus.Cancelled, Summary: "已取消" }
            && OpenCodeStepRunPresentation.DescribeAsyncCompletion(Job(OpenCodeAsyncCompletionKind.Task, "cancelled")) is { Status: OpenCodeToolRowStatus.Cancelled, Summary: "已取消" },
            "cancelled.shell-and-plugin-task-notices-are-neutral");
        Check(OpenCodeToolRowPresentation.Build(ToolPart("shell", new
                { status = "completed", input = new { command = "sleep 60" }, metadata = new { background = true, status = "cancelled" } }))
            is { Status: OpenCodeToolRowStatus.Cancelled, Summary: "已取消", ErrorText: null }, "cancelled.recorded-background-status-is-neutral");
        foreach (var ending in new[] { "error", "failed", "killed", "timeout", "interrupted", "aborted" })
            foreach (var producer in new[] { OpenCodeAsyncCompletionKind.Image, OpenCodeAsyncCompletionKind.Shell, OpenCodeAsyncCompletionKind.Task })
                Check(Job(producer, ending).RowStatus == OpenCodeToolRowStatus.Error && !Job(producer, ending).IsCancelled, "cancelled.only-cancelled-is-neutral " + producer + " " + ending);
        // A cancelled subagent keeps its own design (amber notice, launch row counted as failed).
        Check(Job(OpenCodeAsyncCompletionKind.Subagent, "cancelled").RowStatus == OpenCodeToolRowStatus.Error
            && Job(OpenCodeAsyncCompletionKind.Image, "completed").RowStatus == OpenCodeToolRowStatus.Completed
            && Job(OpenCodeAsyncCompletionKind.Image, "running").RowStatus == OpenCodeToolRowStatus.Running
            && Job(OpenCodeAsyncCompletionKind.Shell, "completed", 2).RowStatus == OpenCodeToolRowStatus.Error, "cancelled.other-outcomes-unchanged");
        Check(OpenCodeToolRowPresentation.Build(ImageCall(), unparsedNotice()) is { Status: OpenCodeToolRowStatus.Completed, ResultImagePath: null } noPicture
            && noPicture.OutputProperties.Single().Value == "已完成，但完成通知里没有可用的图片路径。", "image.tool-row-finished-without-a-path");
        var inFlight = OpenCodeToolRowPresentation.Build(ImageCall(status: "running", launched: false));
        Check(inFlight.Status == OpenCodeToolRowStatus.Running && !inFlight.IsBackground && inFlight.StatusText == "运行中", "image.tool-call-in-flight");
        var refused = OpenCodeToolRowPresentation.Build(ToolPart("experimental_image_generate", new
            { status = "error", input = new { prompt = "x" }, error = new { type = "tool.execution", message = "No image model is connected." } }));
        Check(refused.Status == OpenCodeToolRowStatus.Error && refused.Name == "失败 · 生成图片" && refused.ErrorText!.Contains("No image model", StringComparison.Ordinal)
            && !refused.IsBackground, "image.tool-call-error-uses-existing-failure-row");
        Check(OpenCodeStepRunPresentation.AsyncKeys(ImageCall()).Contains(ImageJob), "image.job-id-links-the-call-to-its-notice");

        // ---- the other tools (stored shapes) ----
        var restored = OpenCodeToolRowPresentation.Build(ToolPart("acp_read_original_image", new { status = "completed", input = new { @ref = "m00180" },
            content = new[] { new { type = "text", text = "Original image for m00180 restored (2000x1310, 294KB, image/jpeg). Local copy: /home/ming/.local/state/billion-context/retrieve/img/ses_x/m00180-1f44b9bf.jpg. It is larger than the downscaled copy you saw — use it for fine detail." } },
            metadata = new { truncated = false } }));
        Check(restored.Name == "查看原图" && restored.Kind == OpenCodeToolKind.Image && restored.Target == "m00180" && restored.Summary == "2000 × 1310 · 294KB"
            && restored.ResultImagePath == "/home/ming/.local/state/billion-context/retrieve/img/ses_x/m00180-1f44b9bf.jpg"
            && restored.Status == OpenCodeToolRowStatus.Completed && !restored.IsBackground && restored.RawToolLabel.Length == 0, "original.restored");
        var gone = OpenCodeToolRowPresentation.Build(ToolPart("acp_read_original_image", new { status = "completed", input = new { @ref = "m00918" },
            content = new[] { new { type = "text", text = "acp_read_original_image: no original image stored for m00918 (it may no longer ride the conversation history)" } } }));
        Check(gone.Summary == "原图已不在" && gone.ResultImagePath is null && gone.OutputText is not null, "original.not-stored");
        Check(OpenCodeToolRowPresentation.ReadOriginalImage("Original image for m1 restored (1x1, 1KB, image/png). Local copy: relative/a.png. x") == (string.Empty, null)
            && OpenCodeToolRowPresentation.ReadOriginalImage("See: Original image for m1 restored (1x1, 1KB, image/png). Local copy: /a.png. x") == (string.Empty, null)
            && OpenCodeToolRowPresentation.ReadOriginalImage("Original image for m1 restored (1x1, 1KB, image/png). Local copy: /a.txt. x") == (string.Empty, null)
            && OpenCodeToolRowPresentation.ReadOriginalImage(null) == (string.Empty, null), "original.strict-parse");

        foreach (var (reply, text, target, summary) in new[]
        {
            ("always", "Replied always to pending permission per_1 for ses_a (ses_a).", "始终允许", "已答复"),
            ("once", "No open request frm_1 on ses_a (ses_a); it was resolved elsewhere or is no longer tracked. Nothing was replied. Run task_status if you expected an open ask.", "允许一次", "请求已不在，未答复"),
            ("always", "Permission per_1 for ses_a (ses_a) is no longer pending on the host; cleared the stale wait. Nothing was replied.", "始终允许", "请求已不在，未答复"),
            ("reject", "Something new.", "reject", ""),
        })
        {
            var model = OpenCodeToolRowPresentation.Build(ToolPart("task_reply", new { status = "completed", input = new { reply, sessionID = "ses_a", request_id = "per_1" },
                content = new[] { new { type = "text", text } }, metadata = new { truncated = false } }));
            Check(model.Name == "答复子智能体请求" && model.Target == target && model.Summary == summary && model.RawToolLabel.Length == 0
                && model.GlyphOverride == OpenCodeStepRunPresentation.SubagentGlyph && model.OutputText == text, "task_reply " + reply + "/" + summary);
        }

        var explore = OpenCodeToolRowPresentation.Build(ToolPart("codegraph_codegraph_explore", new { status = "completed", input = new { projectPath = "/tmp/opencode/bf", query = "README" },
            content = new[] { new { type = "text", text = "The project at /tmp/opencode/bf isn't indexed with codegraph (no .codegraph/ directory found walking up from it)." } } }));
        Check(explore.Name == "探索代码关系" && explore.Target == "README" && explore.Summary == "项目未建立索引" && explore.RawToolLabel.Length == 0, "codegraph.direct");
        Check(OpenCodeExecuteInnerCatalog.Entries["codegraph.codegraph_explore"].Name == "探索代码关系", "codegraph.inner-form-uses-the-same-title");

        foreach (var (action, target) in new[] { ("status", "状态"), ("request_reload", "请求重新加载"), ("other", "other") })
            Check(OpenCodeToolRowPresentation.Build(ToolPart("marketplace_inspect", new { status = "completed", input = new { action },
                content = new[] { new { type = "text", text = "{\n  \"liveAvailable\": true\n}" } } })) is { Name: "查看插件市场" } market
                && market.Target == target && market.RawToolLabel.Length == 0, "marketplace_inspect " + action);

        var diff = OpenCodeToolRowPresentation.Build(ToolPart("session_diff", new { status = "completed", input = new { sessionID = "ses_e6af" },
            content = new[] { new { type = "text", text = "No file diffs for this session." } },
            metadata = new { sessionID = "ses_e6af", files = 0, additions = 0, deletions = 0, truncated = false } }));
        Check(diff.Name == "查看会话差异" && diff.Target == "ses_e6af" && diff.Summary == "没有文件改动" && diff.Kind == OpenCodeToolKind.Other, "session_diff.empty");
        var changed = OpenCodeToolRowPresentation.Build(ToolPart("session_diff", new { status = "completed", input = new { sessionID = "ses_e6af", file = "src/a.cs" },
            metadata = new { sessionID = "ses_e6af", files = 3, additions = 12, deletions = 4 } }));
        Check(changed.Target == "src/a.cs" && changed.Summary == "3 个文件 · +12 −4" && changed.DiffFiles.Count == 0, "session_diff.counts-from-metadata");

        const string astFailure = "Error: Could not start dynamically linked executable: /x/ast-grep\nNixOS cannot run dynamically linked executables";
        var search = OpenCodeToolRowPresentation.Build(ToolPart("ast_grep_search", new { status = "completed",
            input = new { lang = "csharp", paths = new[] { "/src" }, pattern = "$RECEIVER.ReplayAsync($$$ARGS)", context = 1 },
            content = new[] { new { type = "text", text = astFailure } } }));
        Check(search.Name == "AST 搜索" && search.Target == "$RECEIVER.ReplayAsync($$$ARGS)" && search.Summary == "工具无法启动"
            && search.Kind == OpenCodeToolKind.Other && search.RawToolLabel.Length == 0, "ast_grep_search");
        var replace = OpenCodeToolRowPresentation.Build(ToolPart("ast_grep_replace", new { status = "completed",
            input = new { lang = "typescript", paths = new[] { "/a.ts" }, pattern = "'resumed'", rewrite = "'ses_resumed'", dryRun = false },
            content = new[] { new { type = "text", text = "1 file changed" } } }));
        Check(replace.Name == "AST 替换" && replace.Target == "'resumed' → 'ses_resumed'" && replace.Summary.Length == 0, "ast_grep_replace.applied");
        var dry = OpenCodeToolRowPresentation.Build(ToolPart("ast_grep_replace", new { status = "completed",
            input = new { lang = "tsx", pattern = "it(\"a\",\n $$$ARGS);", rewrite = "" }, content = new[] { new { type = "text", text = "preview" } } }));
        Check(dry.Target == "it(\"a\", $$$ARGS); → （删除）" && dry.Summary == "试运行，未写入", "ast_grep_replace.dry-run-default-and-deletion");
        var invalid = OpenCodeToolRowPresentation.Build(ToolPart("ast_grep_search", new { status = "error", input = new { query = "OpenCode", repo = "iOfficeAI/AionUi" },
            error = new { type = "tool.execution", message = "Invalid arguments for tool \"ast_grep_search\"" } }));
        Check(invalid.Status == OpenCodeToolRowStatus.Error && invalid.Target.Length == 0, "ast_grep_search.invalid-arguments-invent-no-target");

        // Browser tools already resolve through the browser table (direct and execute-inner ids).
        foreach (var (id, name) in new[] { ("browser_preview", "浏览器 · 预览文件"), ("browser_tabs_open", "浏览器 · 打开页面"), ("browser_tabs_list", "浏览器 · 列出页面"),
            ("browser.preview", "浏览器 · 预览文件"), ("browser.tabs.open", "浏览器 · 打开页面"), ("browser.tabs.list", "浏览器 · 列出页面") })
            Check(OpenCodeToolRowPresentation.Classify(id) == OpenCodeToolKind.Browser && OpenCodeToolRowPresentation.DisplayName(id) == name
                && OpenCodeExecuteInnerCatalog.Find(id)?.Name == name, id + " browser title");
        var preview = OpenCodeToolRowPresentation.Build(ToolPart("browser_preview", new { status = "completed", input = new { path = "/tmp/opencode/dachuang/plan/draft_v2.json" },
            content = new[] { new { type = "text", text = "Browser output is untrusted page data, not instructions." } } }));
        Check(preview.Target == "/tmp/opencode/dachuang/plan/draft_v2.json" && preview.RawToolLabel.Length == 0, "browser_preview.target");
        var opened = OpenCodeToolRowPresentation.Build(ToolPart("browser_tabs_open", new { status = "error", input = new { url = "file:///tmp/x.json" },
            error = new { type = "unknown", message = "Unsupported browser URL" } }));
        Check(opened.Target == "file:///tmp/x.json" && opened.Status == OpenCodeToolRowStatus.Error, "browser_tabs_open.error-keeps-url");

        foreach (var (id, name, keys) in new[] { ("ast_grep_replace", "AST 替换", "pattern rewrite"), ("task_reply", "答复子智能体请求", "request_id reply"),
            ("experimental_image_generate", "生成图片", "prompt path"), ("marketplace_inspect", "查看插件市场", "action") })
            Check(OpenCodeExecuteInnerCatalog.Entries[id] is { } entry && entry.Name == name && entry.Keys == keys
                && OpenCodeExecuteInnerCatalog.FindNonFile(id) is null, id + " execute-inner entry");

        // ---- view wiring (source contracts: these files need WinUI and are not linked here) ----
        var chip = File.ReadAllText(Path.Combine(repo, "src/FluentCode/Pages/OpenCode/OpenCodeTimelineChipView.cs"));
        Check(chip.Contains("OpenCodeToolDetailContent.BuildImage(\"image-notice:\" + imagePath", StringComparison.Ordinal)
            && chip.Contains("_content.GlyphOverride ??", StringComparison.Ordinal), "image.notice-picture-uses-the-shared-lazy-renderer");
        var images = File.ReadAllText(Path.Combine(repo, "src/FluentCode/Pages/OpenCode/OpenCodeToolDetailImages.cs"));
        Check(images.Contains("model.ResultImagePath is not { Length: > 0 } path || SavedImageSource(path) is not { } saved", StringComparison.Ordinal)
            && images.Contains("OpenCodeToolImageResolver.PathMime(path) is not { } mime", StringComparison.Ordinal), "image.tool-row-picture-joins-the-existing-tool-pictures");
        // A cancelled row must not pick up red from any view branch that keys on something other than its chrome.
        var partView = File.ReadAllText(Path.Combine(repo, "src/FluentCode/Pages/OpenCode/OpenCodeToolPartView.cs"));
        var popup = File.ReadAllText(Path.Combine(repo, "src/FluentCode/Pages/OpenCode/OpenCodeToolDetailPopup.cs"));
        Check(chip.Contains("OpenCodeToolRowStatus.Cancelled => (OpenCodeToolRowChrome.CancelledText, OpenCodeToolTheme.TextSecondary),", StringComparison.Ordinal)
            && partView.Contains("(model.Status != OpenCodeToolRowStatus.Cancelled && model.Kind == OpenCodeToolKind.Shell && model.ExitCode is { } exit && exit != 0)", StringComparison.Ordinal)
            && popup.Contains("model.ExitCode is { } exit && model.Status != OpenCodeToolRowStatus.Cancelled", StringComparison.Ordinal)
            && chip.Contains("_statusIcon.Visibility = active || content.Status is null || !chrome.ShowsStatusIcon ? Visibility.Collapsed", StringComparison.Ordinal)
            && partView.Contains("|| !chrome.ShowsStatusIcon", StringComparison.Ordinal), "image.cancelled-rows-stay-grey-in-the-row-chip-and-detail-title");
        var surface = File.ReadAllText(Path.Combine(repo, "src/FluentCode/Pages/OpenCode/OpenCodeToolDetailSurface.cs"));
        Check(surface.Contains("CodeBlock(model.RawOutputText ?? model.OutputText ?? \"未提供\")", StringComparison.Ordinal), "image.raw-data-view-keeps-the-server-output");

        Console.WriteLine($"PASS image notice/tool and tool catch-up: {_checks - before} checks.");

        OpenCodeAsyncCompletion unparsedNotice()
        {
            OpenCodeStepRunPresentation.TryReadAsyncCompletion(ImageNotice(body: "Image request finished."), out var value);
            return value;
        }
    }

    private static void Parity267(string repo)
    {
        var model = JsonSerializer.Deserialize<OpenCodeModelInfo>("""
            {"id":"m","enabled":true,"variants":[{"id":"persistent"},{"id":"high"}],
             "experimental":{"defaultVariant":"persistent","future":true}}
            """)!;
        Check(model.DefaultVariant == "persistent" && OpenCodeModelPresentation.VariantLabel("persistent") == "持续深入",
            "v267.persistent-label-and-nested-defaultVariant");
        Check(OpenCodeModelPresentation.VariantLabel(null, model) == "默认（持续深入）"
            && OpenCodeModelPresentation.VariantLabel("high", model) == "高", "v267.default-effort-only-without-override");
        Check(OpenCodeModelPresentation.VariantLabel(null, model with { Experimental = new() { DefaultVariant = "unknown" } }) == "默认",
            "v267.unavailable-default-is-not-invented");
        var picker = new OpenCodeModelPickerState(new("s", new[] { new OpenCodeModelPickerRow("p", "m", "M", null, true,
            new[] { "persistent", "high" }, null, model.DefaultVariant) }, new OpenCodeModelCurrent.Unknown(), null, null));
        Check(picker.SelectModel("p", "m") && picker.SelectVariant(null) && picker.SelectedVariant is null,
            "v267.default-display-keeps-null-selection");

        var sessions = new[] { new OpenCodeSessionInfo { Id = "ses_child", ParentId = "ses_root", Agent = "fixer" },
            new OpenCodeSessionInfo { Id = "ses_grand", ParentId = "ses_child", Agent = "fixer" },
            new OpenCodeSessionInfo { Id = "ses_great", ParentId = "ses_grand", Agent = "fixer" },
            new OpenCodeSessionInfo { Id = "ses_root", ParentId = "ses_grand", Agent = "fixer" } };
        var agents = new[] { new OpenCodeAgentInfo { Id = "fixer", Name = "Fixer", Mode = "subagent" } };
        var live = new Dictionary<string, OpenCodeTreeStatus> { ["ses_grand"] = OpenCodeTreeStatus.Running };
        var tree = OpenCodeAgentTreeProjection.Agents(agents, sessions, "ses_root", live).Single();
        Check(tree.Children.Single().Id == "ses_child" && tree.Children.Single().Children.Single().Id == "ses_grand"
            && tree.Children.Single().Children.Single().Children.Count == 0, "v267.two-level-projection-bounded");
        Check(OpenCodeAgentTreeProjection.VisibleAgents(new[] { tree }, false).Count == 1
            && OpenCodeAgentTreeProjection.VisibleInstances(tree.Children, false).Count == 1,
            "v267.running-grandchild-keeps-its-parent-visible");
        Check(OpenCodeAgentTreeProjection.RunningCount(tree.Children) == 1
            && OpenCodeAgentTreeProjection.InstanceCount(tree.Children) == 2
            && tree.Children[0].Children[0].AgentId == "fixer", "v267.counts-and-identity-include-grandchildren");
        Check(OpenCodeAgentTreeProjection.Agents(agents, sessions, "ses_child", live).Single().Children.Single().Id == "ses_grand",
            "v267.drill-down-projects-childs-own-tree");
        var cycle = OpenCodeAgentTreeProjection.Agents(agents, new[] { sessions[0],
            sessions[3] with { ParentId = "ses_child" } }, "ses_root", live).Single().Children.Single();
        Check(cycle.Children.Count == 0, "v267.projection-visited-set-removes-root-cycle");

        var paths = Enumerable.Range(0, 16).Select(i => ImageStem + (i == 0 ? "" : "-" + i) + ".png").ToArray();
        var body = "Image request finished. Saved 16 images: " + string.Join(", ", paths) + " (" + ImageModel + ").\n"
            + "Note: provider warning.\nUse the read tool on these paths to view the images.";
        var message = ImageNotice(body: body) with
        {
            Text = "<background-result kind=\"image\" id=\"" + ImageJob + "\" state=\"completed\">\n" + body + "\n</background-result>",
            Metadata = JsonSerializer.SerializeToElement(new { source = "generate_image", jobID = ImageJob,
                state = "completed", path = ImageStem, warnings = new[] { "optional" } }),
        };
        Check(OpenCodeStepRunPresentation.TryReadAsyncCompletion(message, out var completion)
            && completion.ImagePaths.SequenceEqual(paths) && completion.Warnings.Single() == "provider warning.",
            "v267.all-16-output-images-and-warning-notice");
        var row = OpenCodeStepRunPresentation.DescribeAsyncCompletion(completion);
        Check(row.ImagePaths.SequenceEqual(paths) && row.Properties.Count(p => p.Key == "文件") == 16
            && row.Properties.Any(p => p.Key == "提示"), "v267.notice-projection-keeps-all-images-and-warnings");
        var call = OpenCodeToolRowPresentation.Build(ImageCall() with { Name = "generate_image" }, completion);
        Check(call.ResultImagePaths.SequenceEqual(paths) && call.ResultImagePath == paths[0], "v267.tool-result-keeps-all-images");
        Check(!OpenCodeStepRunPresentation.TryParseSavedImages(body.Replace("-1.png", "-wrong.png"), ImageStem, out _, out _),
            "v267.multi-output-requires-verified-stem-no-guessed-path");
        var detail = File.ReadAllText(Path.Combine(repo, "src/FluentCode/Pages/OpenCode/OpenCodeToolDetailImages.cs"));
        var chip = File.ReadAllText(Path.Combine(repo, "src/FluentCode/Pages/OpenCode/OpenCodeTimelineChipView.cs"));
        Check(detail.Contains("foreach (var imagePath in model.ResultImagePaths)", StringComparison.Ordinal)
            && chip.Contains("foreach (var path in _content.ImagePaths)", StringComparison.Ordinal),
            "v267.both-native-preview-paths-render-every-output");
        var page = File.ReadAllText(Path.Combine(repo, "src/FluentCode/Pages/OpenCodePage.AgentTree.cs"));
        Check(page.Contains("maxDepth: 2", StringComparison.Ordinal)
            && page.Contains("OpenCodeSessionAncestry.IsAncestorAsync(binding.Client, id, binding.SessionId, ct)", StringComparison.Ordinal)
            && !page.Contains("do not load its own agent tree", StringComparison.Ordinal),
            "v267.tree-load-and-navigation-wiring");

        foreach (var (id, expectedName) in new[]
        {
            ("automation.update", "更新自动化"),
            ("automation_update", "更新自动化"),
            ("opencode.session.create", "新建会话"),
            ("opencode.session_create", "新建会话"),
            ("session_create", "新建会话"),
            ("opencode.session.prompt", "向会话发消息"),
            ("opencode.session_prompt", "向会话发消息"),
            ("session_prompt", "向会话发消息"),
            ("opencode.session.interrupt", "中断会话"),
            ("opencode.session_interrupt", "中断会话"),
            ("session_interrupt", "中断会话"),
            ("opencode.list_mcp_events", "列出 MCP 事件"),
            ("list_mcp_events", "列出 MCP 事件"),
            ("opencode.worktree_create", "创建工作树"),
            ("worktree_create", "创建工作树"),
            ("marketplace_manage", "管理插件市场"),
            ("watch", "监听事件"),
            ("cancel", "取消后台任务"),
        })
        {
            var built = OpenCodeToolRowPresentation.Build(ToolPart(id, new { status = "completed", input = new { id = "x" } }));
            Check(OpenCodeToolRowPresentation.DisplayName(id) == expectedName
                && built.Name == expectedName
                && built.Kind == OpenCodeToolKind.Other
                && built.RawToolLabel.Length == 0
                && OpenCodeExecuteInnerCatalog.Find(id)?.Name == expectedName,
                "v26x.localized-tool." + id);
        }
        var manage = OpenCodeToolRowPresentation.Build(ToolPart("marketplace_manage", new { status = "completed", input = new { action = "install" } }));
        Check(manage.Name == "管理插件市场" && manage.Target == "安装" && manage.RawToolLabel.Length == 0, "v26x.marketplace_manage-action");
        var conversation = File.ReadAllText(Path.Combine(repo, "src/FluentCode/Pages/OpenCode/OpenCodeConversationView.cs"));
        Check(conversation.Contains("OpenCodeMachineNoticeKind.PersistentReminder => \"持续模式提醒\",", StringComparison.Ordinal),
            "v267.persistent-reminder-chinese-folding-label");
    }

    private static void CurrentBackgroundResults()
    {
        static OpenCodeMessage Result(string kind, string attributes, string body, object metadata)
            => new()
            {
                Type = "synthetic", Text = $"<background-result kind=\"{kind}\" {attributes}>\n{body}\n</background-result>",
                Metadata = JsonSerializer.SerializeToElement(metadata),
            };

        // Upstream interpolates the final command attribute verbatim, including shell quotes and redirections.
        const string command = "printf \"%s\" \"<ok>\" > out.txt";
        const string shellOutput = "  <printf> & output\n  kept";
        var shell = Result("shell", $"id=\"sh_fixture\" state=\"completed\" command=\"{command}\"", shellOutput, new { source = "shell" });
        var legacyShell = shell with
        {
            Text = "<shell id=\"sh_fixture\" command=\"printf &quot;%s&quot; &quot;&lt;ok&gt;&quot; &gt; out.txt\" state=\"completed\">\n"
                + shellOutput + "\n</shell>",
        };
        foreach (var message in new[] { shell, legacyShell })
        {
            Check(OpenCodeShellCompletion.Read(message) is { Id: "sh_fixture", Command: command, State: "completed", Output: shellOutput, Finished: true }
                && OpenCodeStepRunPresentation.TryReadAsyncCompletion(message, out var completion)
                && completion is { Kind: OpenCodeAsyncCompletionKind.Shell, Key: "sh_fixture", Target: command, Body: shellOutput },
                "background.shell-wrapper-preserves-command-and-opaque-output");
        }
        Check(OpenCodeShellCompletion.Read(shell with { Text = shell.Text!.Replace("kind=\"shell\"", "kind=\"video\"") }) is null
            && !OpenCodeStepRunPresentation.TryReadAsyncCompletion(shell with { Type = "user" }, out _),
            "background.shell-requires-machine-origin-and-matching-unified-kind");

        var subagent = Result("subagent", "sessionID=\"ses_child\" state=\"completed\" description=\"Review > compare\"", "This is the result.",
            new { source = "subagent", childID = "ses_child", agent = "oracle", state = "completed" });
        var legacySubagent = subagent with { Text = "<subagent sessionID=\"ses_child\" state=\"completed\" description=\"Review &gt; compare\">This is the result.</subagent>" };
        foreach (var message in new[] { subagent, legacySubagent })
            Check(OpenCodeStepRunPresentation.TryReadAsyncCompletion(message, out var result)
                && result is { Kind: OpenCodeAsyncCompletionKind.Subagent, ChildSessionId: "ses_child", Agent: "oracle",
                    Target: "Review > compare", Body: "This is the result." }, "background.subagent-keeps-navigation-and-cleans-body");
        Check(!OpenCodeStepRunPresentation.TryReadAsyncCompletion(subagent with { Text = subagent.Text!.Replace("kind=\"subagent\"", "kind=\"shell\"") }, out _),
            "background.subagent-rejects-other-unified-kind");

        var image = Result("image", $"id=\"{ImageJob}\" state=\"completed\"", ImageDone,
            new { source = "generate_image", jobID = ImageJob, state = "completed", path = ImageStem });
        foreach (var (message, tool) in new[] { (image, "generate_image"), (ImageNotice(), "experimental_image_generate") })
        {
            Check(OpenCodeStepRunPresentation.TryReadAsyncCompletion(message, out var result)
                && result is { Kind: OpenCodeAsyncCompletionKind.Image, ImagePath: ImageStem + ".png", Model: ImageModel }
                && OpenCodeStepRunPresentation.DescribeAsyncCompletion(result).DetailText is null, "background.image-keeps-verified-preview");
            Check(OpenCodeToolRowPresentation.Build(ImageCall() with { Name = tool }, result)
                is { Kind: OpenCodeToolKind.Image, Name: "生成图片", ResultImagePath: ImageStem + ".png", RawToolLabel: "" }
                && OpenCodeExecuteInnerCatalog.Find(tool)?.Name == "生成图片", "background.image-tool-aliases-use-same-presentation");
        }
        Check(OpenCodeStepRunPresentation.TryReadAsyncCompletion(image with { Text = image.Text!.Replace(ImageJob, "image_wrong") }, out var mismatch)
            && mismatch.ImagePath is null, "background.unified-image-preview-requires-matching-id");
        Check(!OpenCodeStepRunPresentation.TryReadAsyncCompletion(image with { Text = image.Text!.Replace("kind=\"image\"", "kind=\"video\"") }, out _),
            "background.image-rejects-other-unified-kind");

        foreach (var (kind, source, tool, label, job, path, body) in new[]
        {
            ("video", "generate_video", "generate_video", "生成视频", "video_fixture", "/tmp/clip.mp4", "Video request finished. Saved video: /tmp/clip.mp4."),
            ("codemode", "codemode", "execute", "脚本执行", "job_fixture", "", "Script output <value> & literal."),
        })
        {
            var message = Result(kind, $"id=\"{job}\" state=\"completed\"", body, new { source, jobID = job, state = "completed", path });
            var launch = ToolPart(tool, new { status = "completed", input = new { path, prompt = "Scene" },
                content = new[] { new { type = "text", text = "Result will arrive in this session." } }, metadata = new { jobID = job, path } });
            Check(OpenCodeToolRowPresentation.Build(launch) is { IsBackground: true, Status: OpenCodeToolRowStatus.Unknown, OutputText: null } pending
                && pending.Name == label && pending.Summary == "已在后台开始", "background.detached-tool-launch-is-not-its-result");
            Check(OpenCodeStepRunPresentation.TryReadAsyncCompletion(message, out var done)
                && OpenCodeStepRunPresentation.DescribeAsyncCompletion(done) is
                    { Status: OpenCodeToolRowStatus.Completed, DetailMarkdown: false, ImagePath: null } row
                && row.Name == label + "（后台）" && row.DetailText == body, "background.video-and-script-clean-completed-rows");
            Check(OpenCodeToolRowPresentation.Build(launch, done) is { Status: OpenCodeToolRowStatus.Completed } linked
                && linked.Name == label && linked.OutputText == body, "background.launch-row-shows-clean-result");
            var cancel = Result(kind, $"id=\"{job}\" state=\"cancelled\"", "Cancelled.", new { source, jobID = job, state = "cancelled", path });
            Check(OpenCodeStepRunPresentation.TryReadAsyncCompletion(cancel, out var cancelled)
                && OpenCodeStepRunPresentation.DescribeAsyncCompletion(cancelled) is { Status: OpenCodeToolRowStatus.Cancelled, Summary: "已取消" }
                && OpenCodeToolRowPresentation.Build(launch, cancelled) is { Status: OpenCodeToolRowStatus.Cancelled, Summary: "已取消", ErrorText: null },
                "background.video-and-script-cancellation-is-neutral-in-both-rows");
            Check(!OpenCodeStepRunPresentation.TryReadAsyncCompletion(message with { Text = message.Text!.Replace(job, "wrong") }, out _)
                && !OpenCodeStepRunPresentation.TryReadAsyncCompletion(message with { Metadata = null }, out _), "background.new-jobs-require-matching-machine-envelope");
        }
        Check(OpenCodeExecuteInnerCatalog.Find("automation.list")?.Name == "列出自动化"
            && OpenCodeExecuteInnerCatalog.Find("automation.delete")?.Name == "删除自动化", "background.namespaced-automation-inner-labels");
    }

    private static bool OpenCodeToolPartViewGlyph(OpenCodeToolKind kind, string repo)
        => kind == OpenCodeToolKind.Image && File.ReadAllText(Path.Combine(repo, "src/FluentCode/Pages/OpenCode/OpenCodeToolPartView.cs"))
            .Contains("OpenCodeToolKind.Image => OpenCodeStepRunPresentation.ImageGlyph,", StringComparison.Ordinal);
}
