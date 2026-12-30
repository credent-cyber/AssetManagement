using AssetManagement.Server.Modules.Attendance;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using Xunit;

namespace AssetManagement.Tests
{
    /// <summary>
    /// Punch photos are face images kept for every check-in and check-out, so their size is a
    /// storage and bandwidth cost that repeats forever.
    ///
    /// Both clients already compress. This covers the case they cannot: the server storing whatever
    /// it is handed. Among 76 real punches the median was 73 KB and five were 763 KB to 2.9 MB —
    /// sizes no current client can produce — because an older app build uploaded full-resolution
    /// frames and nothing on this side normalised them.
    /// </summary>
    public class AttendancePhotoServiceTests : IDisposable
    {
        private readonly string _root;
        private readonly AttendancePhotoService _photos;

        public AttendancePhotoServiceTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "credenthr-phototests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            _photos = new AttendancePhotoService(new TestEnv(_root));
        }

        private sealed class TestEnv : IWebHostEnvironment
        {
            public TestEnv(string root) => ContentRootPath = root;
            public string ContentRootPath { get; set; }
            public string WebRootPath { get; set; } = "";
            public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
            public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
            public string ApplicationName { get; set; } = "tests";
            public string EnvironmentName { get; set; } = "Testing";
        }

        /// <summary>A photo-like JPEG: noise rather than flat colour, so it does not compress to nothing.</summary>
        private static byte[] Jpeg(int width, int height, int quality)
        {
            using var image = new Image<Rgb24>(width, height);
            var seed = 12345;
            image.ProcessPixelRows(accessor =>
            {
                for (var y = 0; y < accessor.Height; y++)
                {
                    var row = accessor.GetRowSpan(y);
                    for (var x = 0; x < row.Length; x++)
                    {
                        seed = seed * 1103515245 + 12345;
                        var v = (byte)((seed >> 16) & 0xFF);
                        row[x] = new Rgb24(v, (byte)(v ^ 0x5A), (byte)(y & 0xFF));
                    }
                }
            });

            using var ms = new MemoryStream();
            image.Save(ms, new JpegEncoder { Quality = quality });
            return ms.ToArray();
        }

        private long StoredBytes(string fileName) => new FileInfo(Path.Combine(_root, "App_Data", "AttendancePhotos", fileName)).Length;

        [Fact]
        public async Task An_oversized_photo_is_stored_far_smaller_and_still_readable()
        {
            // Sized to land in the range of the real oversized punches (763 KB - 2.9 MB) while
            // staying under the 5 MB upload cap, which pure noise blows past very easily.
            var original = Jpeg(1500, 2000, 80);
            Assert.InRange(original.Length, 500 * 1024, 5 * 1024 * 1024);

            var (name, error) = await _photos.SaveAsync(Convert.ToBase64String(original));

            Assert.Null(error);
            Assert.NotNull(name);

            var stored = StoredBytes(name!);
            Assert.True(stored < original.Length / 4,
                $"expected a big saving; original {original.Length / 1024} KB, stored {stored / 1024} KB");

            // Still a real image, and still large enough to recognise a face.
            using var opened = Image.Load(Path.Combine(_root, "App_Data", "AttendancePhotos", name!));
            Assert.Equal(800, Math.Max(opened.Width, opened.Height));
            Assert.True(Math.Min(opened.Width, opened.Height) >= 400);
        }

        [Fact]
        public async Task Aspect_ratio_is_preserved()
        {
            var (name, _) = await _photos.SaveAsync(Convert.ToBase64String(Jpeg(1600, 1200, 90)));

            using var opened = Image.Load(Path.Combine(_root, "App_Data", "AttendancePhotos", name!));
            Assert.Equal(800, opened.Width);
            Assert.Equal(600, opened.Height);
        }

        [Fact]
        public async Task A_photo_already_small_is_left_alone()
        {
            // What the clients send today. Re-encoding this would lose quality for no gain.
            var small = Jpeg(640, 480, 70);
            var (name, _) = await _photos.SaveAsync(Convert.ToBase64String(small));

            Assert.Equal(small.Length, StoredBytes(name!));
        }

        [Fact]
        public async Task Something_that_is_not_an_image_is_still_refused()
        {
            var (name, error) = await _photos.SaveAsync(Convert.ToBase64String(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));

            Assert.Null(name);
            Assert.NotNull(error);
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, recursive: true); } catch { /* temp dir */ }
        }
    }
}
