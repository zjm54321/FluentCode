using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

internal static partial class Program
{
    // XAML gives a control its default style by the control's type, and it knows two kinds of type: those of its own
    // core (Button, Grid, RadioButton ...) and those the app's markup declares. A control of the WinUI controls library
    // (InfoBar, Expander, TabView, NavigationView ...) is of neither kind once a class written in code only derives
    // from it: XAML takes the object for a plain Control, refuses the library's style ("Cannot apply a Style with
    // TargetType 'Microsoft.UI.Xaml.Controls.InfoBar' to an object of type 'Microsoft.UI.Xaml.Controls.Control'",
    // 0x800F1000) and the process ends although the app marks the error as handled. NativeUiErrorInfoBar : InfoBar
    // did that to every card that could not be drawn, from 1.2611.21 to 1.2611.23.
    //
    // The rule: the base class of a class in src/FluentCode is declared in src/FluentCode, or is on one of the two
    // lists below, or the class is declared in markup (x:Class), which puts it in the type table XAML is given.
    // How to place a new base type, in https://github.com/microsoft/microsoft-ui-xaml at the tag of the
    // Microsoft.WindowsAppSDK version in src/FluentCode/FluentCode.csproj (winui3/release/2.6.5):
    //   core            src/dxaml/xcp/dxaml/lib/winrtgeneratedclasses/<Name>.g.h exists (Application: FrameworkApplication.g.h)
    //   controls library  a runtimeclass of an .idl under src/controls/dev; never goes on a list: use the stock control
    //                     and set it up from outside, or declare the subclass in markup
    // Names are compared without their namespaces: this is a rule over the syntax, not a proof.
    private static readonly HashSet<string> CoreBases = new(StringComparer.Ordinal)
    {
        "Application", "Window", "Page", "UserControl", "Panel", "Grid", "StackPanel", "Canvas", "Button", "RadioButton",
        "ComboBox", "ComboBoxItem", "TextBox", "RichEditBox", "FrameworkElementAutomationPeer",
    };
    // Not controls: nothing gives them a style. TableViewColumn is WinUI.TableView's column description.
    // FlexPanel is Uno.Toolkit.WinUI's layout panel: its base is Microsoft.UI.Xaml.Controls.Panel (read from the
    // assembly's metadata, 11.0.1), a panel has no default style, and NativeUiFlex is its only subclass.
    private static readonly HashSet<string> OtherBases = new(StringComparer.Ordinal)
    {
        "EventArgs", "Exception", "IOException", "AggregateException", "Stream", "MemoryStream", "ReadOnlyCollection", "TableViewColumn", "FlexPanel",
        // BCL timer wait wrapper and System.Text.Json converters have no XAML styling contract.
        "WaitHandle", "JsonConverter",
    };

    /// <summary>The classes whose base class is not declared in the sources, not on a list, and not made known to XAML by markup.</summary>
    private static List<string> UnreviewedBases(IReadOnlyList<(string File, string Text)> sources, IReadOnlySet<string> markupClasses)
    {
        var types = sources.SelectMany(source => CSharpSyntaxTree.ParseText(source.Text).GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>()
            .Select(type => (source.File, Type: type))).ToList();
        var own = types.Select(item => item.Type.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);
        var found = new List<string>();
        foreach (var (file, type) in types)
        {
            // Only a class has a base class, and it is the first entry of its base list; an interface there means none.
            if (type.BaseList is not { } bases || type is StructDeclarationSyntax or InterfaceDeclarationSyntax
                || type is RecordDeclarationSyntax { ClassOrStructKeyword: var keyword } && keyword.IsKind(SyntaxKind.StructKeyword)) continue;
            var name = SimpleName(bases.Types[0].Type);
            var isInterface = name.Length > 1 && name[0] == 'I' && char.IsUpper(name[1]);
            if (isInterface || own.Contains(name) || CoreBases.Contains(name) || OtherBases.Contains(name) || markupClasses.Contains(type.Identifier.ValueText)) continue;
            found.Add($"{type.Identifier.ValueText} : {name} ({file})");
        }
        return found;
    }

    private static string SimpleName(TypeSyntax type) => type switch
    {
        QualifiedNameSyntax qualified => SimpleName(qualified.Right),
        AliasQualifiedNameSyntax alias => SimpleName(alias.Name),
        GenericNameSyntax generic => generic.Identifier.ValueText,
        _ => type.ToString(),
    };

    private static void ControlBaseTypes(string repo)
    {
        // The declaration that ended the app, among shapes the rule must let pass.
        (string, string)[] sample =
        [
            ("Sample.cs", "namespace FluentCode.Pages.OpenCode;\n"
                + "internal sealed partial class NativeUiErrorInfoBar : InfoBar { }\n"
                + "internal sealed partial class Tile : RadioButton { }\n"
                + "internal sealed class Slot : Microsoft.UI.Xaml.Controls.Panel { private sealed class Inner : Tile { } }\n"
                + "internal sealed class Peer(Tile owner) : FrameworkElementAutomationPeer(owner), System.IDisposable { public void Dispose() { } }\n"
                + "internal sealed class Changed(int value) : System.EventArgs { internal int Value => value; }\n"
                + "internal sealed class Names : System.Collections.ObjectModel.ReadOnlyCollection<string> { internal Names() : base([]) { } }\n"
                + "internal sealed class TimerSignal : System.Threading.WaitHandle { }\n"
                + "internal sealed class UtcConverter : System.Text.Json.Serialization.JsonConverter<System.DateTimeOffset> { }\n"
                + "internal sealed class Lease : System.IDisposable { public void Dispose() { } }\n"
                + "internal readonly record struct Extent(double Width) : System.IEquatable<Extent>;\n"
                + "internal interface IFlip : System.IDisposable { }\n"),
        ];
        var caught = UnreviewedBases(sample, new HashSet<string>());
        Check(caught.Count == 1 && caught[0] == "NativeUiErrorInfoBar : InfoBar (Sample.cs)",
            "source guard: a class written in code only that derives from InfoBar is reported, and only that class: " + string.Join("; ", caught));
        Check(UnreviewedBases(sample, new HashSet<string> { "NativeUiErrorInfoBar" }).Count == 0,
            "source guard: the same class declared in markup is known to XAML and passes");

        var root = Path.Combine(repo, "src/FluentCode");
        static bool Built(string path) => path.Replace('\\', '/') is var text && (text.Contains("/obj/", StringComparison.Ordinal) || text.Contains("/bin/", StringComparison.Ordinal));
        var sources = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories).Where(path => !Built(path))
            .Select(path => (Path.GetRelativePath(root, path).Replace('\\', '/'), File.ReadAllText(path))).ToList();
        var markup = Directory.EnumerateFiles(root, "*.xaml", SearchOption.AllDirectories).Where(path => !Built(path))
            .SelectMany(path => Regex.Matches(File.ReadAllText(path), "x:Class=\"(?:[\\w.]+\\.)?(\\w+)\"").Select(match => match.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);
        Check(sources.Count >= 400 && markup.Contains("MainWindow") && markup.Contains("OpenCodePage"),
            $"source guard: the base type rule reads the product's sources and markup ({sources.Count} files, {markup.Count} markup classes)");
        var unreviewed = UnreviewedBases(sources, markup);
        Check(unreviewed.Count == 0,
            "source guard: a class written in code only derives from a type of src/FluentCode, a core XAML type or a reviewed type, never from a control of the "
            + "WinUI controls library (XAML cannot give such a subclass its style and the app ends; see ControlBaseTypeTests.cs): " + string.Join("; ", unreviewed));
        CancellationDispatcherContracts(sources);
    }

    private static bool IsRegistration(InvocationExpressionSyntax invocation) => invocation.Expression switch
    {
        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText is "Register" or "UnsafeRegister",
        MemberBindingExpressionSyntax member => member.Name.Identifier.ValueText is "Register" or "UnsafeRegister",
        _ => false,
    };

    private static bool IsRootReceiver(ExpressionSyntax receiver)
    {
        var name = receiver switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            _ => "",
        };
        return name.EndsWith("root", StringComparison.OrdinalIgnoreCase) || name == "owner";
    }

    private static IEnumerable<int> UncapturedDispatchers(string source)
    {
        var syntax = CSharpSyntaxTree.ParseText(source).GetRoot();
        foreach (var invocation in syntax.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(IsRegistration))
        {
            // Syntax-only check: examine registration arguments, including nested lambdas, not nearby UI-thread code.
            var unsafeAccess = invocation.ArgumentList.DescendantNodes().Any(node => node switch
            {
                IdentifierNameSyntax { Identifier.ValueText: "DispatcherQueue" } => true,
                MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Content" } access => IsRootReceiver(access.Expression),
                ConditionalAccessExpressionSyntax conditional => IsRootReceiver(conditional.Expression)
                    && conditional.WhenNotNull.DescendantNodesAndSelf().OfType<MemberBindingExpressionSyntax>()
                        .Any(binding => binding.Name.Identifier.ValueText == "Content"),
                _ => false,
            });
            if (unsafeAccess) yield return invocation.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
        }
    }

    private static void CancellationDispatcherContracts(IReadOnlyList<(string File, string Text)> sources)
    {
        Check(UncapturedDispatchers("""
            ct.Register(() => root.Content.Hide());
            ct.Register(() => dialog.DispatcherQueue.TryEnqueue(Close));
            ct.Register(() => _overlay?.DispatcherQueue.TryEnqueue(Close));
            ct.Register(() => DispatcherQueue.TryEnqueue(Close));
            ct.Register(() => root?.Content.Hide());
            var dispatcher = owner.DispatcherQueue;
            ct.Register(() => dispatcher.TryEnqueue(() => dialog.Hide()));
            """).SequenceEqual(new[] { 1, 2, 3, 4, 5 }),
            "cancellation dispatcher guard catches direct and conditional WinUI lookups but accepts a pre-captured queue");
        var violations = sources.SelectMany(source => UncapturedDispatchers(source.Text)
            .Select(line => $"{source.File}:{line}")).ToArray();
        Check(violations.Length == 0, "cancellation callbacks must use the UI thread's pre-captured queue: " + string.Join(", ", violations));

        var overlay = sources.Single(source => source.File == "Pages/OpenCode/OpenCodeComputerUseOverlay.cs").Text;
        var capture = overlay.IndexOf("var dispatcher = DispatcherQueue.GetForCurrentThread()", StringComparison.Ordinal);
        var register = overlay.IndexOf("ct.Register(", StringComparison.Ordinal);
        Check(capture >= 0 && register > capture, "CUA consent captures its queue before registering the deadline");
        var syntax = CSharpSyntaxTree.ParseText(overlay).GetRoot();
        Check(syntax.DescendantNodes().OfType<TryStatementSyntax>().Any(node =>
            node.Block.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(call => call.Expression.ToString() == "dialog.Hide")
            && node.Catches.Any(handler => handler.Declaration?.Type.ToString() == "Exception")),
            "CUA cancellation tolerates Hide racing the dialog's presentation or dismissal");
    }

    private static bool CreatesDialog(string text)
    {
        var root = CSharpSyntaxTree.ParseText(text).GetRoot();
        return root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Any(node => SimpleName(node.Type) == "ContentDialog")
            || root.DescendantNodes().OfType<ImplicitObjectCreationExpressionSyntax>().Any(node =>
                node.Parent is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax declaration } }
                && SimpleName(declaration.Type) == "ContentDialog")
            || Regex.IsMatch(text, @"<(?:\w+:)?ContentDialog\b");
    }

    private static void PopupThemeContracts(string repo)
    {
        Check(CreatesDialog("var dialog = new Microsoft.UI.Xaml.Controls.ContentDialog();")
            && CreatesDialog("ContentDialog dialog = new();")
            && CreatesDialog("<ContentDialog Title=\"Test\"/>")
            && !CreatesDialog("var dialog = ThemeResources.CreateDialog(owner);"),
            "dialog guard catches explicit, target-typed and XAML construction, but accepts the shared factory");
        var root = Path.Combine(repo, "src/FluentCode");
        var bypasses = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(path => Path.GetExtension(path) is ".cs" or ".xaml")
            .Where(path => !path.Replace('\\', '/').Contains("/obj/") && !path.Replace('\\', '/').Contains("/bin/"))
            .Where(path => Path.GetRelativePath(root, path).Replace('\\', '/') != "Services/Appearance/ThemeResources.cs")
            .Where(path => CreatesDialog(File.ReadAllText(path)))
            .Select(path => Path.GetRelativePath(root, path)).ToArray();
        Check(bypasses.Length == 0, "all dialogs must inherit the live owner theme through ThemeResources.CreateDialog: " + string.Join(", ", bypasses));
        string Read(string file) => File.ReadAllText(Path.Combine(root, "Pages/OpenCode", file));
        Check(Read("OpenCodeChildChatWindow.cs").Contains("ThemeResources.BindPopupTheme("),
            "read-only child chat binds its PopupRoot overlay to the owner theme");
        Check(!Read("OpenCodeCommandPaletteDialog.cs").Contains("ThemeResources.Brush("),
            "command palette rows use live ThemeResource styles, never off-tree brush snapshots");
        Check(!Read("OpenCodeComposerBitmapCache.cs").Contains("Application.Current.Resources[themeKey]")
            && Read("OpenCodeComposerBitmapCache.cs").Contains("ThemeResources.Brush(key.Theme, themeKey)"),
            "bitmap renderer resolves the explicit cache theme, not the startup application theme");
        foreach (var file in new[] { "OpenCodeContextMenu.cs", "OpenCodePickerFlyout.cs", "OpenCodeBrowserButton.cs", "OpenCodeContextRing.cs" })
            Check(Read(file).Contains("ThemeResources.BindFlyoutTheme("), "flyout theme binding: " + file);
    }
}
