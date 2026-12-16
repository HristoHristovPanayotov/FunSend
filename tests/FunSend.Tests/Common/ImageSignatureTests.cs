using FunSend.Services.Common;

namespace FunSend.Tests.Common;

[TestFixture]
public class ImageSignatureTests
{
    private static byte[] Png() =>
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D];

    private static byte[] Jpeg() =>
        [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01];

    private static byte[] Webp() =>
        [0x52, 0x49, 0x46, 0x46, 0x24, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50];

    [Test]
    public void Recognises_a_png() => Assert.That(ImageSignature.Detect(Png()), Is.EqualTo(".png"));

    [Test]
    public void Recognises_a_jpeg() => Assert.That(ImageSignature.Detect(Jpeg()), Is.EqualTo(".jpg"));

    [Test]
    public void Recognises_a_webp() => Assert.That(ImageSignature.Detect(Webp()), Is.EqualTo(".webp"));

    [Test]
    public void Does_not_recognise_a_windows_executable()
    {
        byte[] exe = [0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00, 0x04, 0x00, 0x00, 0x00];

        Assert.That(ImageSignature.Detect(exe), Is.Null);
    }

    [Test]
    public void Does_not_recognise_plain_text()
        => Assert.That(ImageSignature.Detect("not an image"u8), Is.Null);

    [Test]
    public void Does_not_recognise_an_empty_file()
        => Assert.That(ImageSignature.Detect([]), Is.Null);

    [Test]
    public void A_riff_container_that_is_not_webp_is_refused()
    {
        // RIFF....WAVE, a sound file.
        byte[] wav = [0x52, 0x49, 0x46, 0x46, 0x24, 0x00, 0x00, 0x00, 0x57, 0x41, 0x56, 0x45];

        Assert.That(ImageSignature.Detect(wav), Is.Null);
    }

    [Test]
    public void A_header_cut_short_is_refused()
        => Assert.That(ImageSignature.Detect(Webp().AsSpan(0, 6)), Is.Null);

    [TestCase(".png")]
    [TestCase(".PNG")]
    public void A_png_matches_the_png_extension(string extension)
        => Assert.That(ImageSignature.Matches(Png(), extension), Is.True);

    [TestCase(".jpg")]
    [TestCase(".jpeg")]
    public void Both_spellings_of_jpeg_match_the_same_bytes(string extension)
        => Assert.That(ImageSignature.Matches(Jpeg(), extension), Is.True);

    [Test]
    public void A_png_does_not_match_a_jpg_extension()
        => Assert.That(ImageSignature.Matches(Png(), ".jpg"), Is.False);

    [Test]
    public void An_executable_matches_nothing()
    {
        byte[] exe = [0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00, 0x04, 0x00, 0x00, 0x00];

        Assert.Multiple(() =>
        {
            Assert.That(ImageSignature.Matches(exe, ".jpg"), Is.False);
            Assert.That(ImageSignature.Matches(exe, ".png"), Is.False);
            Assert.That(ImageSignature.Matches(exe, ".webp"), Is.False);
        });
    }
}
