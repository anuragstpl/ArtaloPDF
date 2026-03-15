using ArtaloPDF.Fonts;
using ArtaloPDF.Model;
using ArtaloPDF.Styles;

namespace ArtaloPDF.Layout;

/// <summary>Two-pass table layout: determines column widths then lays out cells.</summary>
internal sealed class TableLayout
{
    private readonly StyleResolver   _styles;
    private readonly NumberingResolver _numbering;
    private readonly Document        _doc;

    public TableLayout(StyleResolver styles, NumberingResolver numbering, Document doc)
    {
        _styles    = styles;
        _numbering = numbering;
        _doc       = doc;
    }

    /// <summary>
    /// Layout a table into a list of LayoutBoxes positioned starting at (startX, startY) PDF coords.
    /// Returns the total height consumed.
    /// </summary>
    public float Layout(Table table, float startX, float startY, float availableWidth,
                        float pageHeight, float marginTop, float marginBottom,
                        List<LayoutBox> boxes)
    {
        // Determine column widths
        var colWidths = ResolveColumnWidths(table, availableWidth);
        int numCols   = colWidths.Count;
        if (numCols == 0) return 0f;

        float tableX = startX + table.Properties.LeftIndentPt;
        float curY   = startY;  // descending from top

        // Render borders as we go
        var borderBoxes = new List<LayoutBox>();
        float tableTop  = startY;
        float tableW    = colWidths.Sum();

        foreach (var row in table.Rows)
        {
            float rowHeight = row.HeightPt ?? 0f;
            var cellLayouts = new List<List<LayoutBox>>();
            var cellHeights = new List<float>();

            int colIdx = 0;
            foreach (var cell in row.Cells)
            {
                int span     = Math.Max(1, cell.Properties.GridSpan);
                float cellW  = 0f;
                for (int c = colIdx; c < Math.Min(colIdx + span, numCols); c++)
                    cellW += colWidths[c];

                float padL = cell.Properties.PaddingLeftPt;
                float padR = cell.Properties.PaddingRightPt;
                float padT = cell.Properties.PaddingTopPt;
                float padB = cell.Properties.PaddingBottomPt;
                float innerW = Math.Max(1f, cellW - padL - padR);

                var cellBoxes  = new List<LayoutBox>();
                float cellInnerH = 0f;

                if (!cell.Properties.VMergeContinue)
                {
                    // Layout cell content
                    var engine = new LayoutEngine(_styles, _numbering, _doc);
                    cellInnerH = engine.LayoutBodyElements(
                        cell.Content,
                        tableX + GetColOffset(colWidths, colIdx) + padL,
                        curY - padT,  // start below top padding
                        innerW,
                        pageHeight, marginTop, marginBottom,
                        cellBoxes,
                        forceSinglePage: true);  // cells don't page-break
                }

                cellLayouts.Add(cellBoxes);
                cellHeights.Add(cell.Properties.VMergeContinue ? 0f : cellInnerH
                    + cell.Properties.PaddingTopPt + cell.Properties.PaddingBottomPt);

                colIdx += span;
            }

            // Row height = max of all cells
            if (!row.HeightExact || rowHeight == 0f)
                rowHeight = Math.Max(rowHeight, cellHeights.Count > 0 ? cellHeights.Max() : 0f);
            if (rowHeight < 4f) rowHeight = 4f;

            // Add cell boxes to output
            foreach (var cb in cellLayouts)
                boxes.AddRange(cb);

            // Draw cell backgrounds and borders
            colIdx = 0;
            foreach (var cell in row.Cells)
            {
                int span    = Math.Max(1, cell.Properties.GridSpan);
                float cellX = tableX + GetColOffset(colWidths, colIdx);
                float cellW = 0f;
                for (int c = colIdx; c < Math.Min(colIdx + span, numCols); c++)
                    cellW += colWidths[c];

                // Cell shading
                var shading = cell.Properties.Shading ?? table.Properties.Shading;
                if (shading?.FillHex is not null && shading.FillHex != "auto" && shading.FillHex != "FFFFFF")
                {
                    boxes.Add(new LayoutBox
                    {
                        Kind     = LayoutBoxKind.Shading,
                        ShadingX = cellX,
                        ShadingY = curY - rowHeight,
                        ShadingW = cellW,
                        ShadingH = rowHeight,
                        BgColorHex = shading.FillHex
                    });
                }

                // Cell borders
                EmitCellBorders(boxes, cell, table, cellX, curY, cellW, rowHeight, colIdx, numCols,
                    table.Rows.IndexOf(row), table.Rows.Count);

                colIdx += span;
            }

            curY -= rowHeight;
        }

        // Table outer border
        float totalHeight = tableTop - curY;
        EmitTableOuterBorder(boxes, table, tableX, tableTop, tableW, totalHeight);

        return totalHeight;
    }

    private static float GetColOffset(List<float> colWidths, int upToCol)
    {
        float offset = 0f;
        for (int i = 0; i < Math.Min(upToCol, colWidths.Count); i++)
            offset += colWidths[i];
        return offset;
    }

    private List<float> ResolveColumnWidths(Table table, float availableWidth)
    {
        if (table.GridColWidthsPt.Count > 0)
        {
            // Use grid widths from tblGrid, possibly scaling
            float gridTotal = table.GridColWidthsPt.Sum();
            if (gridTotal <= 0f) return table.GridColWidthsPt.ToList();

            float scale = 1f;
            if (table.Properties.WidthUnit == TableWidthUnit.Pct && table.Properties.WidthPt.HasValue)
                scale = table.Properties.WidthPt.Value / 100f;
            else if (table.Properties.WidthPt.HasValue && table.Properties.WidthUnit == TableWidthUnit.Dxa)
                scale = Math.Min(table.Properties.WidthPt.Value / gridTotal, availableWidth / gridTotal);
            else
                scale = Math.Min(1f, availableWidth / gridTotal);

            return table.GridColWidthsPt.Select(w => w * scale).ToList();
        }

        // No grid: distribute evenly
        if (table.Rows.Count == 0) return new List<float>();
        int numCols = table.Rows.Max(r => r.Cells.Sum(c => Math.Max(1, c.Properties.GridSpan)));
        if (numCols == 0) return new List<float>();

        float colW = availableWidth / numCols;
        return Enumerable.Repeat(colW, numCols).ToList();
    }

    private void EmitCellBorders(List<LayoutBox> boxes, TableCell cell, Table table,
        float cellX, float cellTop, float cellW, float rowH,
        int colIdx, int numCols, int rowIdx, int numRows)
    {
        var tb = cell.Properties.Borders ?? table.Properties.Borders;
        if (tb is null) return;

        float cellBottom = cellTop - rowH;
        float lw = 0.5f; // default line width

        void Line(TableBorderLine? bl, float x1, float y1, float x2, float y2)
        {
            if (bl is null || bl.Style == BorderStyle.None) return;
            boxes.Add(new LayoutBox
            {
                Kind = LayoutBoxKind.Rule,
                RuleX1 = x1, RuleY1 = y1, RuleX2 = x2, RuleY2 = y2,
                RuleWidth = Math.Max(0.5f, bl.WidthPt),
                RuleColorHex = bl.ColorHex ?? "000000"
            });
        }

        Line(tb.Top    ?? table.Properties.Borders?.InsideH, cellX,       cellTop,    cellX + cellW, cellTop);
        Line(tb.Bottom ?? table.Properties.Borders?.InsideH, cellX,       cellBottom, cellX + cellW, cellBottom);
        Line(tb.Left   ?? table.Properties.Borders?.InsideV, cellX,       cellBottom, cellX,         cellTop);
        Line(tb.Right  ?? table.Properties.Borders?.InsideV, cellX + cellW, cellBottom, cellX + cellW, cellTop);
    }

    private void EmitTableOuterBorder(List<LayoutBox> boxes, Table table,
        float tableX, float tableTop, float tableW, float tableH)
    {
        var tb = table.Properties.Borders;
        if (tb is null) return;

        float tableBottom = tableTop - tableH;

        void Line(TableBorderLine? bl, float x1, float y1, float x2, float y2)
        {
            if (bl is null || bl.Style == BorderStyle.None) return;
            boxes.Add(new LayoutBox
            {
                Kind = LayoutBoxKind.Rule,
                RuleX1 = x1, RuleY1 = y1, RuleX2 = x2, RuleY2 = y2,
                RuleWidth = Math.Max(0.5f, bl.WidthPt),
                RuleColorHex = bl.ColorHex ?? "000000"
            });
        }

        Line(tb.Top,    tableX,          tableTop,    tableX + tableW,  tableTop);
        Line(tb.Bottom, tableX,          tableBottom, tableX + tableW,  tableBottom);
        Line(tb.Left,   tableX,          tableBottom, tableX,           tableTop);
        Line(tb.Right,  tableX + tableW, tableBottom, tableX + tableW,  tableTop);
    }
}
