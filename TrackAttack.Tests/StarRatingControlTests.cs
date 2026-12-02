using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TrackAttack.Views;

namespace TrackAttack.Tests;

public sealed class StarRatingControlTests
{
    [Theory]
    [InlineData(23)]
    [InlineData(40)]
    public async Task ProgressRingIsCenteredOnTheNextStar(int size)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var star = RenderFirstStar(size, showProgress: false);
                var ring = RenderFirstStar(size, showProgress: true);
                Assert.True(Math.Abs(star.X - ring.X) <= 0.5, $"Horizontal centers differ: {star.X} and {ring.X}");
                Assert.True(Math.Abs(star.Y - ring.Y) <= 0.5, $"Vertical centers differ: {star.Y} and {ring.Y}");
                completion.SetResult();
            }
            catch (Exception exception) { completion.SetException(exception); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task;
    }

    private static Point RenderFirstStar(int size, bool showProgress)
    {
        var height = (int)Math.Ceiling(size * 1.25);
        var control = new StarRatingControl { FontSize = size, ShowProgress = showProgress };
        var width = showProgress ? size * 6 : size * 5;
        control.Measure(new Size(width, height));
        control.Arrange(new Rect(0, 0, width, height));
        control.UpdateLayout();
        var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        image.Render(control);
        var pixels = new byte[width * height * 4];
        image.CopyPixels(pixels, width * 4, 0);

        var minX = size;
        var minY = height;
        var maxX = -1;
        var maxY = -1;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < size; x++)
        {
            if (pixels[(y * width + x) * 4 + 3] == 0)
                continue;
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y);
            maxY = Math.Max(maxY, y);
        }
        Assert.True(maxX >= minX && maxY >= minY);
        return new Point((minX + maxX) / 2.0, (minY + maxY) / 2.0);
    }
}
