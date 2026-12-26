namespace MotorPdf.Core.Tests;

public sealed class DocumentCachesTests
{
    private static PdfStream Stream() => new(PdfDictionary.Empty, Array.Empty<byte>());

    private static DecodedImage Image(int bytes) =>
        new() { Width = bytes, Height = 1, Components = 1, BitsPerComponent = 8, Samples = new byte[bytes] };

    [Fact]
    public void An_image_is_found_again_only_when_read_the_same_way()
    {
        var caches = new DocumentCaches();
        var stream = Stream();
        var image = Image(10);
        Assert.Same(image, caches.AddImage(stream, stencil: false, components: 3, image));

        Assert.True(caches.TryGetImage(stream, false, 3, out var found));
        Assert.Same(image, found);
        Assert.False(caches.TryGetImage(stream, true, 3, out _));
        Assert.False(caches.TryGetImage(stream, false, 1, out _));
        Assert.False(caches.TryGetImage(Stream(), false, 3, out _));
    }

    [Fact]
    public void The_image_used_longest_ago_makes_room_for_a_new_one()
    {
        var caches = new DocumentCaches(imageBudget: 100);
        PdfStream a = Stream(), b = Stream(), c = Stream();
        caches.AddImage(a, false, 1, Image(40));
        caches.AddImage(b, false, 1, Image(40));
        Assert.True(caches.TryGetImage(a, false, 1, out _)); // a is now the most recent

        caches.AddImage(c, false, 1, Image(40));
        Assert.True(caches.TryGetImage(a, false, 1, out _));
        Assert.False(caches.TryGetImage(b, false, 1, out _));
        Assert.True(caches.TryGetImage(c, false, 1, out _));
        Assert.Equal(80, caches.ImageBytes);
    }

    [Fact]
    public void An_image_bigger_than_the_budget_is_not_kept()
    {
        var caches = new DocumentCaches(imageBudget: 100);
        var stream = Stream();
        var big = Image(101);
        Assert.Same(big, caches.AddImage(stream, false, 1, big));
        Assert.False(caches.TryGetImage(stream, false, 1, out _));
        Assert.Equal(0, caches.ImageBytes);
    }

    [Fact]
    public void The_first_font_or_image_kept_wins_when_two_threads_build_it()
    {
        var caches = new DocumentCaches();
        var stream = Stream();
        var first = Image(4);
        caches.AddImage(stream, false, 1, first);
        Assert.Same(first, caches.AddImage(stream, false, 1, Image(4)));

        var dictionary = new PdfDictionary(new Dictionary<PdfName, PdfObject>());
        Assert.Null(caches.AddFont(dictionary, null));
        Assert.True(caches.TryGetFont(dictionary, out var font));
        Assert.Null(font);
    }

    [Fact]
    public void Many_threads_adding_and_reading_images_keep_the_budget()
    {
        var caches = new DocumentCaches(imageBudget: 1000);
        var streams = Enumerable.Range(0, 50).Select(_ => Stream()).ToArray();
        Parallel.For(0, 20_000, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            var stream = streams[i % streams.Length];
            if (!caches.TryGetImage(stream, false, 1, out _)) caches.AddImage(stream, false, 1, Image(64));
        });
        Assert.InRange(caches.ImageBytes, 64, 1000);
    }
}
