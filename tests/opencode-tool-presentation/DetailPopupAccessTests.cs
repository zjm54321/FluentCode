using System;
using System.IO;
using System.Linq;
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
        InvocationExpressionSyntax[] Calls(Microsoft.CodeAnalysis.SyntaxNode scope, string expression) => scope.DescendantNodes()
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
}
