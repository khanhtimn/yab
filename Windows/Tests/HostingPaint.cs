using System.Drawing;

public static class HostingPaint
{
    public sealed class Reading
    {
        public string Status { get; set; }
        public int Samples { get; set; }
        public int PageSamplesBefore { get; set; }
        public int PageSamplesAfter { get; set; }
        public bool PageReferenceBefore { get; set; }
        public bool PageReferenceAfter { get; set; }

        public override string ToString()
        {
            return string.Format("{0}: row page-color samples {1}/{2} before, {3}/{2} after; " +
                "uncovered page {4} before, {5} after", Status, PageSamplesBefore, Samples,
                PageSamplesAfter, PageReferenceBefore, PageReferenceAfter);
        }
    }

    public static Reading Compare(Bitmap before, Bitmap after, Rectangle row, Point reference)
    {
        var reading = new Reading();
        var bounds = new Rectangle(Point.Empty, before.Size);
        if (before.Size != after.Size || row.Width < 6 || row.Height < 4 ||
            !bounds.Contains(row) || !bounds.Contains(reference) || row.Contains(reference))
        {
            reading.Status = "InvalidGeometry";
            return reading;
        }

        reading.PageReferenceBefore = IsPageColor(before.GetPixel(reference.X, reference.Y));
        reading.PageReferenceAfter = IsPageColor(after.GetPixel(reference.X, reference.Y));
        for (int column = 1; column <= 5; column++)
        {
            for (int line = 1; line <= 3; line++)
            {
                int x = row.Left + row.Width * column / 6;
                int y = row.Top + row.Height * line / 4;
                reading.Samples++;
                if (IsPageColor(before.GetPixel(x, y))) reading.PageSamplesBefore++;
                if (IsPageColor(after.GetPixel(x, y))) reading.PageSamplesAfter++;
            }
        }

        if (!reading.PageReferenceBefore || reading.PageSamplesBefore != reading.Samples)
            reading.Status = "BaselineMissing";
        else if (!reading.PageReferenceAfter)
            reading.Status = "PageReferenceMissing";
        else if (reading.PageSamplesAfter != 0)
            reading.Status = "RowStillShowsPage";
        else
            reading.Status = "Painted";
        return reading;
    }

    private static bool IsPageColor(Color color)
    {
        return color.R < 50 && color.G > 150 && color.B > 70 && color.B < 130;
    }
}
