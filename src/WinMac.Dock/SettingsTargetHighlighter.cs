// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// Adapted from PowerToys SettingsTargetHighlighter.cs.
// See docs/licenses/PowerToys-MIT.txt for the license.

using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace WinMac.Dock;

internal sealed class SettingsTargetHighlighter
{
    private const float GlowBlurRadius = 16f;
    private const float GlowOpacity = 0.3f;
    private const float HighContrastGlowOpacity = 0.8f;
    private const float HighlightPadding = 4f;

    // Marks our glow visual. GetElementChildVisual may return a different projection
    // wrapper for the same visual, so ownership is checked by tag, not by reference.
    private const string HighlightVisualComment = "WinMac.Dock.SettingsLinkHighlight";
    private static readonly TimeSpan HighlightDuration = TimeSpan.FromMilliseconds(1986);

    private readonly AccessibilitySettings _accessibilitySettings = new();
    private ActiveHighlight? _activeHighlight;
    private bool _isClosed;

    internal void Highlight(FrameworkElement target, bool animationsEnabled)
    {
        Clear();
        if (_isClosed || target.ActualWidth <= 0 || target.ActualHeight <= 0)
        {
            return;
        }

        try
        {
            // Preserve controls that already own a composition child visual; a leftover
            // glow of ours is replaced instead.
            if (ElementCompositionPreview.GetElementChildVisual(target) is { } existing &&
                !IsHighlightVisual(existing))
            {
                return;
            }

            var compositor = ElementCompositionPreview.GetElementVisual(target).Compositor;
            var highContrast = _accessibilitySettings.HighContrast;
            var dropShadow = compositor.CreateDropShadow();
            dropShadow.BlurRadius = GlowBlurRadius;
            dropShadow.Color = GetHighlightColor(highContrast);
            dropShadow.Offset = Vector3.Zero;
            dropShadow.Opacity = 0f;

            var spriteVisual = compositor.CreateSpriteVisual();
            spriteVisual.Comment = HighlightVisualComment;
            spriteVisual.Offset = new Vector3(-HighlightPadding, -HighlightPadding, 0);
            spriteVisual.Shadow = dropShadow;
            spriteVisual.RelativeSizeAdjustment = Vector2.One;
            spriteVisual.Size = new Vector2(HighlightPadding * 2);

            var timer = target.DispatcherQueue.CreateTimer();
            timer.Interval = HighlightDuration;

            var highlight = new ActiveHighlight(this, target, spriteVisual, timer);
            _activeHighlight = highlight;
            ElementCompositionPreview.SetElementChildVisual(target, spriteVisual);

            if (animationsEnabled && !highContrast)
            {
                var animation = compositor.CreateScalarKeyFrameAnimation();
                animation.InsertKeyFrame(0f, 0f);
                animation.InsertKeyFrame(0.5f, GlowOpacity);
                animation.InsertKeyFrame(1f, 0f);
                animation.Duration = HighlightDuration;
                dropShadow.StartAnimation(nameof(dropShadow.Opacity), animation);
            }
            else
            {
                dropShadow.Opacity = highContrast ? HighContrastGlowOpacity : GlowOpacity;
            }

            highlight.Start();
        }
        catch (Exception ex)
        {
            Clear();
            Log.Write(ex);
        }
    }

    internal void Clear()
    {
        var highlight = _activeHighlight;
        _activeHighlight = null;
        highlight?.Clear();
    }

    internal void Close()
    {
        if (_isClosed)
        {
            return;
        }

        Clear();
        _isClosed = true;
    }

    private static bool IsHighlightVisual(Visual visual) =>
        string.Equals(visual.Comment, HighlightVisualComment, StringComparison.Ordinal);

    private static Color GetHighlightColor(bool highContrast) =>
        (Color)Application.Current.Resources[
            highContrast ? "SystemColorHighlightColor" : "SystemAccentColorLight2"];

    private void Complete(ActiveHighlight highlight)
    {
        if (!ReferenceEquals(_activeHighlight, highlight))
        {
            return;
        }

        _activeHighlight = null;
        highlight.Clear();
    }

    private sealed class ActiveHighlight
    {
        private readonly SettingsTargetHighlighter _owner;
        private readonly FrameworkElement _target;
        private readonly SpriteVisual _visual;
        private readonly DispatcherQueueTimer _timer;
        private bool _isCleared;

        internal ActiveHighlight(
            SettingsTargetHighlighter owner,
            FrameworkElement target,
            SpriteVisual visual,
            DispatcherQueueTimer timer)
        {
            _owner = owner;
            _target = target;
            _visual = visual;
            _timer = timer;
            _timer.Tick += Timer_Tick;
            _target.Unloaded += Target_Unloaded;
        }

        internal void Start() => _timer.Start();

        internal void Clear()
        {
            if (_isCleared)
            {
                return;
            }

            _isCleared = true;
            _timer.Stop();
            _timer.Tick -= Timer_Tick;
            _target.Unloaded -= Target_Unloaded;

            try
            {
                // Hide through our own reference first so the glow disappears even if
                // detaching below does not find it.
                _visual.IsVisible = false;
                if (ElementCompositionPreview.GetElementChildVisual(_target) is { } current &&
                    IsHighlightVisual(current))
                {
                    ElementCompositionPreview.SetElementChildVisual(_target, null);
                }
            }
            catch (Exception ex)
            {
                Log.Write(ex);
            }
        }

        private void Timer_Tick(DispatcherQueueTimer sender, object args) => _owner.Complete(this);

        private void Target_Unloaded(object sender, RoutedEventArgs args) => _owner.Complete(this);
    }
}
