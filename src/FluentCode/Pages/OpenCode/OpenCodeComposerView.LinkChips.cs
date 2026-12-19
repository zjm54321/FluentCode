using System;
using System.Linq;
using FluentCode.Services.Appearance;
using FluentCode.Services.OpenCode;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace FluentCode.Pages.OpenCode;

internal sealed partial class OpenCodeComposerView
{
    private OpenCodeComposerImagePaste? _imagePaste;
    private Guid? _hoverToken;
    private Point? _chipHoverPoint;
    /// <summary>Set by the page that can open sessions. Without it a pasted session id stays text, as before.</summary>
    internal OpenCodeSessionLinkHost? SessionLinks { get; set; }
    private void OnChipPointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (_editor is not { } editor || _composing || !IsControlDown()) return;
        var point = args.GetCurrentPoint(editor);
        if (point.Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonReleased
            && editor.HitToken(point.Position) is { Kind: OpenCodeComposerInlineKind.Link } token)
        {
            args.Handled = true;
            if (OpenCodeSessionLink.SessionId(token.Value) is { } session) SessionLinks?.Open(session);
            else _ = OpenCodeLinkChipView.OpenAsync(token.Value);
        }
    }
    private void OnChipPointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (_editor is not { } editor || _composing) return;
        _chipHoverPoint = args.GetCurrentPoint(editor).Position;
        RefreshChipHover();
    }
    private void RefreshChipHover()
    {
        if (_editor is not { } editor || _chipHoverPoint is not { } point) return;
        var token = _composing ? null : editor.HitToken(point);
        if (_hoverToken == token?.Id) return;
        _hoverToken = token?.Id;
        object? content = token?.Label;
        if (token is { Kind: OpenCodeComposerInlineKind.Link } link && OpenCodeLinkChipParser.Parse(link.Value) is { } chip)
            content = OpenCodeLinkChipView.CreateCard(chip);
        else if (token is { Kind: OpenCodeComposerInlineKind.Link } named && OpenCodeSessionLink.SessionId(named.Value) is { } session)
            content = SessionLinks?.Describe(session) ?? session;
        ToolTipService.SetToolTip(editor, content is null ? null : ThemeResources.BindToolTipTheme(new ToolTip { Content = content }, editor));
    }
    private void OnChipPointerExited(object sender, PointerRoutedEventArgs args) => ClearChipHover();
    private void ClearChipHover()
    {
        _chipHoverPoint = null;
        _hoverToken = null;
        if (_editor is { } editor) ToolTipService.SetToolTip(editor, null);
    }

    internal OpenCodeComposerLinkSpan? LinkAtCaret()
    {
        if (_editor is not { } editor || _composing) return null;
        var document = editor.ModelDocument;
        var point = editor.TakeChipContextPoint();
        var selection = editor.NativeSelection;
        var item = point is { } pointer
            ? editor.HitToken(pointer) is { Kind: OpenCodeComposerInlineKind.Link } hit
                ? document.Objects.FirstOrDefault(x => x.Token.Id == hit.Id) : default
            : document.Objects.FirstOrDefault(x => x.Token.Kind == OpenCodeComposerInlineKind.Link
                && (x.Position == selection.Start || selection.Start == selection.End && x.Position + 1 == selection.Start));
        return item.Token is null ? null : new(document.TextOffset(item.Position), item.Token.Value, item.Token.Value);
    }
    internal void ConvertLinkToText(OpenCodeComposerLinkSpan link) => ReplaceLink(link, link.Url);
    internal void DeleteLink(OpenCodeComposerLinkSpan link) => ReplaceLink(link, "");
    private void ReplaceLink(OpenCodeComposerLinkSpan link, string text)
    {
        if (_editor is not { } editor || editor.IsReadOnly || _composing || !FlushForIntent()) return;
        var document = editor.ModelDocument;
        var item = document.Objects.FirstOrDefault(x => x.Token.Kind == OpenCodeComposerInlineKind.Link
            && document.TextOffset(x.Position) == link.Start && x.Token.Value == link.Url);
        if (item.Token is null) return;
        var next = document.Replace(item.Position, 1, text);
        editor.StageDocument(next, new(item.Position + text.Length, item.Position + text.Length));
        FlushForIntent();
        RequestRender();
    }

    /// <summary>One model observation owns staged bytes, inline IDs and text under the existing paste acknowledgment.</summary>
    internal bool InsertImagePaste(OpenCodeComposerImagePaste paste)
    {
        if (_editor is not { } editor || _composing || !FlushForIntent() || _source().Token != paste.Token
            || editor.Text != paste.BeforeText || editor.SelectionStart != paste.SelectionStart
            || editor.SelectionLength != paste.SelectionLength) return false;
        _imagePaste = paste;
        try
        {
            var caret = paste.NativeCaret;
            editor.StageDocument(paste.Document, new(caret, caret));
            var accepted = FlushForIntent() && _sync?.BaselineToken == _source().Token;
            if (accepted) _sync!.Reconcile();
            return accepted;
        }
        finally { _imagePaste = null; }
    }
    internal bool InsertPlainPaste(OpenCodeComposerToken token, string text)
    {
        if (_editor is not { } editor || _composing || !FlushForIntent() || _source().Token != token || _source().IsBusy) return false;
        var before = editor.ModelDocument;
        var selection = editor.NativeSelection;
        var document = before.Replace(selection.Start, selection.End - selection.Start, text);
        var caret = selection.Start + document.Length - (before.Length - (selection.End - selection.Start));
        editor.StageDocument(document, new(caret, caret));
        return FlushForIntent();
    }
}
