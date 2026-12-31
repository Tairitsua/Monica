namespace Monica.AI.Assistant.UI.Conversation;

// Small outline fragments also used by the inline reference editor in a bare Product document.
internal static class ChatIcons
{
    private static string Draw(string path) =>
        $"<path fill=\"none\" stroke=\"currentColor\" stroke-width=\"1.7\" stroke-linecap=\"round\" stroke-linejoin=\"round\" d=\"{path}\"/>";

    internal static readonly string Shield = Draw("M12 2 4 5v6c0 5 3 8.5 8 11 5-2.5 8-6 8-11V5L12 2Zm-4 10 3 3 5-6");
    internal static readonly string ArrowRight = Draw("M4 12h16m-6-6 6 6-6 6");
    internal static readonly string ArrowUpRight = Draw("M6 18 18 6M7 6h11v11");
    internal static readonly string Check = Draw("M4 12l5 5L20 6");
    internal static readonly string ChevronDown = Draw("M5 9l7 7 7-7");
    internal static readonly string ChevronLeft = Draw("M15 5l-7 7 7 7");
    internal static readonly string ChevronRight = Draw("M9 5l7 7-7 7");
    internal static readonly string ChevronUp = Draw("M5 15l7-7 7 7");
    internal static readonly string Clock = Draw("M12 3a9 9 0 1 1 0 18 9 9 0 0 1 0-18M12 7v6l4 2");
    internal static readonly string Close = Draw("M6 6l12 12M18 6 6 18");
    internal static readonly string Copy = Draw("M9 9h11v11H9zM5 15H4V4h11v1");
    internal static readonly string Edit = Draw("M4 16 16 4l4 4L8 20H4zm10-10 4 4");
    internal static readonly string Error = Draw("M12 3a9 9 0 1 1 0 18 9 9 0 0 1 0-18M12 7v6m0 3v.4");
    internal static readonly string FileText = Draw("M5 3h9l5 5v13H5zM14 3v6h5M9 13h6m-6 4h5");
    internal static readonly string History = Draw("M4 5v5h5M4 10a8.5 8.5 0 1 1 1 7M12 7v6l4 2");
    internal static readonly string ImageOff = Draw("M3 3l18 18M8 4h12v12M4 8v12h12M5 16l4-4 5 5");
    internal static readonly string List = Draw("M4 6h1m4 0h11M4 12h1m4 0h11M4 18h1m4 0h11");
    internal static readonly string Minimize = Draw("M3 9h6V3m6 0v6h6M3 15h6v6m6 0v-6h6");
    internal static readonly string Paperclip = Draw("M8 13 16 5a3 3 0 0 1 4 4L10 19a5 5 0 0 1-7-7L13 2M7 14a1.6 1.6 0 0 0 2 2l8-8");
    internal static readonly string Puzzle = Draw("M4 4h6a2 2 0 1 1 4 0h5v6a2 2 0 1 1 0 4v6h-5a2 2 0 1 0-4 0H4v-6a2 2 0 1 0 0-4z");
    internal static readonly string Refresh = Draw("M20 4v6h-6M4 20v-6h6M20 10a8.5 8.5 0 0 0-15-3m-1 7a8.5 8.5 0 0 0 15 3");
    internal static readonly string SearchOff = Draw("M3 3l18 18M8 4a7 7 0 0 1 9 9M4 8a7 7 0 0 0 9 9");
    internal static readonly string Send = Draw("M3 11 21 3l-8 18-2-8zM11 13 21 3");
    internal static readonly string Sparkle = Draw("M10 3Q9 11 2 12q7 1 8 9 1-8 8-9-7-1-8-9M18 2v6m-3-3h6");
    internal static readonly string Stop = Draw("M6 6h12v12H6z");
    internal static readonly string Workflow = Draw("M3 4h7v6H3zM14 14h7v6h-7zM6 10v7h8");
    internal static readonly string Wrench = Draw("M15 4a5 5 0 0 0-5 7L3 18l3 3 7-7a5 5 0 0 0 7-5l-4 2-3-3z");
    internal static readonly string Add = Draw("M4 12h16M12 4v16");
    internal static readonly string Expand = Draw("M4 10V4h6m4 0h6v6m0 4v6h-6m-4 0H4v-6");
    internal static readonly string Pin = Draw("M14 3l7 7-4 1-4 4v4L5 11h4l4-4zM9 15l-6 6");
    internal static readonly string Panel = Draw("M3 5h18v14H3zM14 5v14");
    internal static readonly string Back = Draw("M20 12H4m6-6-6 6 6 6");
    internal static readonly string More = Draw("M6 12h.2m5.8 0h.2m5.8 0h.2");
}
