namespace Monica.Office.Excel.Annotations
{
    /// <summary>
    /// Excel header font attribute (for export only)
    /// <para>1. Apply to classes and properties. It affects the header row only.</para>
    /// <para>2. If both the class and the property define it, the property-level setting takes precedence.</para>
    /// <para>Numeric codes depend on the export format. A value of -1 leaves an optional setting unspecified.</para>
    /// </summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Property)]
    public sealed class HeaderFontAttribute : Attribute
    {
        /// <summary>
        /// Color index
        /// </summary>
        public short Color { get; set; } = -1;

        /// <summary>
        /// Font size in points
        /// </summary>
        public short FontHeightInPoints { get; set; } = -1;

        /// <summary>
        /// Font name
        /// </summary>
        public string? FontName { get; set; }
        /// <summary>
        /// Font height
        /// </summary>
        public double FontHeight { get; set; } = -1;
        /// <summary>
        /// Whether italic is enabled
        /// </summary>
        public bool IsItalic { get; set; }
        /// <summary>
        /// Whether strikethrough is enabled
        /// </summary>
        public bool IsStrikeout { get; set; }
        /// <summary>
        /// Superscript or subscript setting
        /// </summary>
        public short TypeOffset { get; set; } = -1;
        /// <summary>
        /// Underline type
        /// </summary>
        public short Underline { get; set; } = -1;
        /// <summary>
        /// Character set
        /// </summary>
        public short Charset { get; set; } = -1;
        /// <summary>
        /// Whether bold is enabled. Default: true.
        /// </summary>
        public bool IsBold { get; set; }

        /// <summary>
        /// Initializes a new instance.
        /// </summary>
        public HeaderFontAttribute()
        {
            IsBold = true;
        }
    }
}
