using System;
using System.IO;
using System.Linq;
using FluentCode.Pages.OpenCode;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

internal static partial class Program
{
    /// <summary>
    /// The detail popup needs WinUI, so it cannot run here. These guards read its syntax tree (calls, their
    /// arguments and the member they sit in), not loose text: each one states something the code does.
    /// What a screen reader then says is not testable in this runner.
    /// </summary>
    private static void DetailPopupAccessibility(string repo)
    {
        var root = CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(repo,
            "src/FluentCode/Pages/OpenCode/OpenCodeToolDetailPopup.cs"))).GetRoot();
        var popup = root.DescendantNodes().OfType<ClassDeclarationSyntax>().Single(c => c.Identifier.ValueText == "OpenCodeToolDetailPopup");
        InvocationExpressionSyntax[] Calls(SyntaxNode scope, string expression) => scope.DescendantNodes()
            .OfType<InvocationExpressionSyntax>().Where(call => call.Expression.ToString() == expression).ToArray();
        string[] Arguments(InvocationExpressionSyntax call) => call.ArgumentList.Arguments.Select(a => a.ToString()).ToArray();
        MethodDeclarationSyntax Method(string name) => popup.Members.OfType<MethodDeclarationSyntax>().Single(m => m.Identifier.ValueText == name);

        // The pinned view is a dialog for assistive technology: flagged once, on its popup, when the popup is created.
        var constructor = popup.Members.OfType<ConstructorDeclarationSyntax>().Single();
        var dialogFlags = Calls(root, "AutomationProperties.SetIsDialog");
        Check(dialogFlags.Length == 1 && Arguments(dialogFlags[0]).SequenceEqual(new[] { "_dialogPopup", "true" })
            && dialogFlags[0].Ancestors().Contains(constructor),
            "a11y: the pinned view's popup, and nothing else, is flagged as a dialog");

        // The dialog carries the view's name: one method names the popup and both surfaces, and both title paths use it.
        var naming = Method("SetAccessibleName");
        var named = Calls(naming, "AutomationProperties.SetName");
        Check(named.Select(call => Arguments(call)[0]).OrderBy(target => target, StringComparer.Ordinal)
                .SequenceEqual(new[] { "_dialogPopup", "_dialogPresenter", "_previewPresenter" })
            && named.All(call => Arguments(call)[1] == naming.ParameterList.Parameters.Single().Identifier.ValueText),
            "a11y: one name reaches the dialog popup, the large surface and the preview");
        foreach (var title in new[] { "UpdateTitle", "UpdateToolTitle" })
            Check(Calls(Method(title), "SetAccessibleName").Length == 1, "a11y: " + title + " names the view through SetAccessibleName");
        Check(Calls(root, "AutomationProperties.SetName").Count(call => Arguments(call)[0] is "_dialogPopup" or "_dialogPresenter" or "_previewPresenter") == 3,
            "a11y: no title path names a surface on its own and leaves the dialog popup unnamed");

        // The title of the large view is a level-1 heading; the preview's title is not.
        var chrome = root.DescendantNodes().OfType<ClassDeclarationSyntax>().Single(c => c.Identifier.ValueText == "Chrome")
            .Members.OfType<ConstructorDeclarationSyntax>().Single();
        var headings = Calls(root, "AutomationProperties.SetHeadingLevel");
        Check(headings.Length == 1 && headings[0].Ancestors().Contains(chrome)
            && Arguments(headings[0])[0] == "Name" && Arguments(headings[0])[1].EndsWith("AutomationHeadingLevel.Level1", StringComparison.Ordinal)
            && headings[0].Ancestors().OfType<IfStatementSyntax>().FirstOrDefault()?.Condition.ToString() == "large",
            "a11y: only the large view's title is a level-1 heading");
    }

    /// <summary>Esc for the hover preview: the rule runs here; how the popup listens for the key is read from its syntax tree.</summary>
    private static void DetailPreviewEscape(string repo)
    {
        // The rule: an Esc nobody claimed, while a preview is showing. Every other combination leaves the preview alone.
        foreach (var mode in new[] { OpenCodeDetailPopupMode.None, OpenCodeDetailPopupMode.Preview, OpenCodeDetailPopupMode.Large })
            foreach (var isEscape in new[] { false, true })
                foreach (var claimed in new[] { false, true })
                    Check(OpenCodeDetailPopupLayout.PreviewTakesEscape(isEscape, claimed, mode)
                        == (isEscape && !claimed && mode == OpenCodeDetailPopupMode.Preview),
                        $"preview Esc rule: escape={isEscape} claimed={claimed} mode={mode}");

        var root = CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(repo,
            "src/FluentCode/Pages/OpenCode/OpenCodeToolDetailPopup.cs"))).GetRoot();
        var popup = root.DescendantNodes().OfType<ClassDeclarationSyntax>().Single(c => c.Identifier.ValueText == "OpenCodeToolDetailPopup");
        MethodDeclarationSyntax Method(string name) => popup.Members.OfType<MethodDeclarationSyntax>().Single(m => m.Identifier.ValueText == name);
        string[] Observed(SyntaxNode scope) => scope.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(call => call.Expression.ToString() == "ObserveEscape").Select(call => call.ArgumentList.Arguments.Single().ToString()).ToArray();

        // The key handler is a named method, attached and detached in one place, on whatever element ObserveEscape is given.
        var subscriptions = root.DescendantNodes().OfType<AssignmentExpressionSyntax>()
            .Where(assignment => assignment.Right.ToString() == "OnRootKeyDown").ToArray();
        var observe = Method("ObserveEscape");
        Check(subscriptions.Length == 2 && subscriptions.All(assignment => assignment.Ancestors().Contains(observe)
                && assignment.Left is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "KeyDown" })
            && subscriptions.Count(assignment => assignment.IsKind(SyntaxKind.AddAssignmentExpression)) == 1
            && subscriptions.Count(assignment => assignment.IsKind(SyntaxKind.SubtractAssignmentExpression)) == 1,
            "preview Esc: one KeyDown subscription and its removal, both inside ObserveEscape");
        // A plain subscription never sees handled events. AddHandler(..., handledEventsToo) would; it must not be used for this.
        Check(root.DescendantNodes().OfType<IdentifierNameSyntax>().Count(name => name.Identifier.ValueText == "OnRootKeyDown") == 2,
            "preview Esc: the handler is used by those two statements only, never passed to a registration that includes handled events");

        // Lifetime: attached only after a preview opened, on the window's root content; released on every way out of the preview.
        var show = Method("Show");
        var attach = show.DescendantNodes().OfType<InvocationExpressionSyntax>().Single(call => call.Expression.ToString() == "ObserveEscape"
            && call.ArgumentList.Arguments.Single().ToString() == "root.Content");
        var opened = show.DescendantNodes().OfType<AssignmentExpressionSyntax>().Single(assignment =>
            assignment.Left.ToString() == "_previewPopup.IsOpen" && assignment.Right.ToString() == "true");
        Check(attach.SpanStart > opened.SpanStart && attach.Ancestors().OfType<ElseClauseSyntax>().FirstOrDefault() is { } previewBranch
            && opened.Ancestors().Contains(previewBranch), "preview Esc: listening starts in the preview branch, after the preview is open");
        Check(Observed(show).OrderBy(argument => argument, StringComparer.Ordinal).SequenceEqual(new[] { "null", "root.Content" })
            && Observed(Method("Close")).SequenceEqual(new[] { "null" })
            && Observed(root).Length == 3,
            "preview Esc: released when the popup closes and when the preview becomes the large view; attached nowhere else");

        // The handler asks the tested rule with the event's own key and Handled flag, closes, and leaves the event as it found it.
        var handler = Method("OnRootKeyDown");
        var rule = handler.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Single(call => call.Expression.ToString() == "OpenCodeDetailPopupLayout.PreviewTakesEscape");
        Check(rule.ArgumentList.Arguments.Select(argument => argument.ToString())
                .SequenceEqual(new[] { "e.Key == VirtualKey.Escape", "e.Handled", "_mode" })
            && rule.Parent is PrefixUnaryExpressionSyntax { Parent: IfStatementSyntax { Statement: var skipped } }
            && skipped.DescendantNodesAndSelf().OfType<ReturnStatementSyntax>().Any()
            && handler.DescendantNodes().OfType<InvocationExpressionSyntax>().Count(call => call.Expression.ToString() == "Close") == 1,
            "preview Esc: the handler closes the preview only when the rule says so");
        Check(!handler.DescendantNodes().OfType<AssignmentExpressionSyntax>().Any(),
            "preview Esc: the key is not marked handled (text input and accelerators still get it)");
    }
}
