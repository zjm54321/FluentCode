// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using FluentCode.Services.Configuration;
using FluentCode.Services.NativeUi;
using Microsoft.UI.Xaml;

namespace FluentCode.Pages.OpenCode;

internal sealed partial class NativeUiRenderer
{
    /// <summary>
    /// The rule's answer for one element (Services/NativeUi/NativeUiAutoLoad.cs). It is read on every pass, so a
    /// card follows the switch in the settings the next time it is drawn; what is already loaded stays.
    /// </summary>
    private static NativeUiAutoLoadDecision LoadDecision(string kind, string? address)
        => NativeUiAutoLoad.Decide(NativeUiAutoLoad.Setting(AppServices.Settings.Current?.NativeUiMap), kind, address);

    /// <summary>
    /// Runs an element's own load routine once, when the element is in or near the visible part of the transcript
    /// (within <see cref="NativeUiAutoLoad.ViewportMargin"/>). The framework reports where the visible part is,
    /// measured from the element, on every scroll and layout change; a card in a transcript that is not shown is
    /// not laid out and so never starts. The element owns the only reference to this object, and
    /// <see cref="Detach"/> removes both handlers when the element is disposed.
    /// </summary>
    private sealed class AutoStart
    {
        private readonly FrameworkElement _element;
        private Action? _start;
        private bool _near, _wanted;
        internal AutoStart(FrameworkElement element)
        {
            _element = element; element.EffectiveViewportChanged += OnViewport; element.Loaded += OnLoaded;
        }
        /// <summary>Called on every pass: whether the element should still load by itself, and how.</summary>
        internal void Want(bool wanted, Action start) { _wanted = wanted; _start = start; Try(); }
        internal void Detach()
        {
            _element.EffectiveViewportChanged -= OnViewport; _element.Loaded -= OnLoaded; _wanted = false; _start = null;
        }
        private void OnViewport(FrameworkElement sender, EffectiveViewportChangedEventArgs args)
        {
            var viewport = args.EffectiveViewport;
            _near = NativeUiAutoLoad.Near(viewport.Y, viewport.Height, sender.ActualHeight); Try();
        }
        private void OnLoaded(object sender, RoutedEventArgs args) => Try();
        private void Try()
        {
            if (!_wanted || !_near || !_element.IsLoaded || _start is not { } start) return;
            _wanted = false; start();
        }
    }
}
