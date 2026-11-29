namespace Dograc.Core.Models;

/// <summary>
/// Adaptive density tiers calculated from the actual WPF window DIP width (DPI-aware).
/// </summary>
public enum LayoutDensityMode
{
    Compact,
    Standard,
    Comfortable
}

/// <summary>
/// Resolved adaptive layout measurements for the Main Shell and content pages.
/// </summary>
public sealed record AdaptiveLayoutSpec(
    LayoutDensityMode Mode,
    double DefaultSidebarWidth,
    double DefaultContextPanelWidth,
    double OuterHorizontalPadding,
    double OuterVerticalPadding,
    double PanelGap,
    double PagePadding,
    double ChatMaxWidth,
    double ChatHorizontalPadding,
    double ComposerPadding,
    double ComposerMinHeight,
    double ControlGap,
    double SectionGap);

/// <summary>
/// Pure adaptive breakpoint calculator honoring Compact (&lt;1280), Standard (1280-1599), and Comfortable (&gt;=1600) DIP thresholds.
/// </summary>
public static class AdaptiveLayoutCalculator
{
    public const double StandardMinWidth = 1280;
    public const double ComfortableMinWidth = 1600;

    public static AdaptiveLayoutSpec Calculate(double windowDipWidth)
    {
        if (windowDipWidth > 0 && windowDipWidth < StandardMinWidth)
        {
            return new AdaptiveLayoutSpec(
                Mode: LayoutDensityMode.Compact,
                DefaultSidebarWidth: 220,
                DefaultContextPanelWidth: 280,
                OuterHorizontalPadding: 8,
                OuterVerticalPadding: 6,
                PanelGap: 4,
                PagePadding: 24,
                ChatMaxWidth: 720,
                ChatHorizontalPadding: 24,
                ComposerPadding: 14,
                ComposerMinHeight: 96,
                ControlGap: 8,
                SectionGap: 24);
        }

        if (windowDipWidth >= ComfortableMinWidth)
        {
            return new AdaptiveLayoutSpec(
                Mode: LayoutDensityMode.Comfortable,
                DefaultSidebarWidth: 280,
                DefaultContextPanelWidth: 368,
                OuterHorizontalPadding: 16,
                OuterVerticalPadding: 12,
                PanelGap: 8,
                PagePadding: 40,
                ChatMaxWidth: 800,
                ChatHorizontalPadding: 32,
                ComposerPadding: 20,
                ComposerMinHeight: 112,
                ControlGap: 16,
                SectionGap: 32);
        }

        return new AdaptiveLayoutSpec(
            Mode: LayoutDensityMode.Standard,
            DefaultSidebarWidth: 260,
            DefaultContextPanelWidth: 344,
            OuterHorizontalPadding: 12,
            OuterVerticalPadding: 8,
            PanelGap: 8,
            PagePadding: 32,
            ChatMaxWidth: 760,
            ChatHorizontalPadding: 28,
            ComposerPadding: 20,
            ComposerMinHeight: 112,
            ControlGap: 12,
            SectionGap: 28);
    }
}

/// <summary>
/// Context-aware empty states for the Chat Workspace so users always see clear actionable next steps.
/// </summary>
public enum ChatEmptyStateKind
{
    ServiceUnavailable,
    NoWorkspace,
    NoDocuments,
    DocumentsNotIndexed,
    ReadyNoMessages
}

public static class ChatEmptyStateResolver
{
    public static ChatEmptyStateKind Resolve(
        bool isServiceReady,
        bool hasWorkspace,
        int totalDocumentCount,
        int indexedDocumentCount)
    {
        if (!isServiceReady)
        {
            return ChatEmptyStateKind.ServiceUnavailable;
        }

        if (!hasWorkspace)
        {
            return ChatEmptyStateKind.NoWorkspace;
        }

        if (totalDocumentCount <= 0)
        {
            return ChatEmptyStateKind.NoDocuments;
        }

        if (indexedDocumentCount <= 0)
        {
            return ChatEmptyStateKind.DocumentsNotIndexed;
        }

        return ChatEmptyStateKind.ReadyNoMessages;
    }
}
