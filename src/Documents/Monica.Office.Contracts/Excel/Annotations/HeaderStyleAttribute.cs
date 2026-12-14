using System.ComponentModel.DataAnnotations;

namespace Monica.Office.Excel.Annotations
{
    /// <summary>
    /// Excel header style attribute (for export only)
    /// <para>1. Apply to classes and properties. It affects the header row only.</para>
    /// <para>2. If both the class and the property define it, the property-level setting takes precedence.</para>
    /// <para>Numeric codes depend on the export format. A value of -1 leaves an optional setting unspecified.</para>
    /// </summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Property)]
    public sealed class HeaderStyleAttribute : Attribute
    {
        /// <summary>
        /// Shrink to fit
        /// </summary>
        public bool ShrinkToFit { get; set; }

        /// <summary>
        /// Whether the column width is adjusted automatically. Default: false.
        /// <para>If <see cref="ColumnSize"/> &gt; 0, <see cref="ColumnSize"/> takes effect.</para>
        /// </summary>
        public bool ColumnAutoSize { get; set; }

        /// <summary>
        /// Column width
        /// <para>Unit: characters.</para>
        /// <para>Range: [0-255].</para>
        /// </summary>
        [Range(0, 255)]
        public int ColumnSize { get; set; } = -1;

        /// <summary>
        /// Data format
        /// </summary>
        public string? DataFormat { get; set; }

        /// <summary>
        /// Whether text wraps automatically
        /// </summary>
        public bool WrapText { get; set; }

        /// <summary>
        /// Indentation
        /// </summary>
        public short Indention { get; set; } = -1;

        /// <summary>
        /// Horizontal alignment code. Default: 2.
        /// </summary>
        public short Alignment { get; set; }

        /// <summary>
        /// Vertical alignment code. Default: 1.
        /// </summary>
        public short VerticalAlignment { get; set; }

        /// <summary>
        /// Whether the cell is hidden
        /// </summary>
        public bool IsHidden { get; set; }

        /// <summary>
        /// Whether the cell is locked. Default: true.
        /// </summary>
        public bool IsLocked { get; set; }

        /// <summary>
        /// Rotation
        /// </summary>
        public short Rotation { get; set; } = -1;

        /// <summary>
        /// Left border
        /// </summary>
        public short BorderLeft { get; set; } = -1;

        /// <summary>
        /// Right border
        /// </summary>
        public short BorderRight { get; set; } = -1;

        /// <summary>
        /// Top border
        /// </summary>
        public short BorderTop { get; set; } = -1;

        /// <summary>
        /// Bottom border
        /// </summary>
        public short BorderBottom { get; set; } = -1;

        /// <summary>
        /// Left border color
        /// </summary>
        public short LeftBorderColor { get; set; } = -1;

        /// <summary>
        /// Right border color
        /// </summary>
        public short RightBorderColor { get; set; } = -1;

        /// <summary>
        /// Top border color
        /// </summary>
        public short TopBorderColor { get; set; } = -1;

        /// <summary>
        /// Bottom border color
        /// </summary>
        public short BottomBorderColor { get; set; } = -1;
        /// <summary>
        /// Fill pattern
        /// </summary>
        public short FillPattern { get; set; } = -1;

        /// <summary>
        /// Fill background color
        /// </summary>
        public short FillBackgroundColor { get; set; } = -1;

        /// <summary>
        /// Fill foreground color
        /// </summary>
        public short FillForegroundColor { get; set; } = -1;

        /// <summary>
        /// Diagonal border color
        /// </summary>
        public short BorderDiagonalColor { get; set; } = -1;

        /// <summary>
        /// Diagonal border line style
        /// </summary>
        public short BorderDiagonalLineStyle { get; set; } = -1;

        /// <summary>
        /// Diagonal border
        /// </summary>
        public int BorderDiagonal { get; set; } = -1;

        /// <summary>
        /// Initializes a new instance.
        /// </summary>
        public HeaderStyleAttribute()
        {
            IsLocked = true;
            Alignment = 2;
            VerticalAlignment = 1;
        }
    }
}
