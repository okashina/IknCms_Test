using IKNCMS.Controllers;
using IKNCMS.Models;
using IKNCMS.Services;
using IKNCMS.Services.Interfaces;
using IKNCMS.Utils;
using IKNCMS.Utils.Interfaces;
using k8s.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using SharpCompress.Archives.SevenZip;
using System;
using System.Collections.Generic;
using System.IO.Compression;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace IKNCMS_TEST;

public class InstalledModuleControllerTests
{
    public record FileSpec(string FileName, byte[] Content);

    public static TheoryData<FileSpec[], HttpStatusCode> InstallSevenZipModule_Cases =>
        new()
        {
            // ❌ wrong extension
            {
                new[]
                {
                    new FileSpec(
                        "module.png",
                        new byte[] { 0x37, 0x7A, 0xBC, 0xAE, 0x00 } // 7z header bytes
                    )
                },
                HttpStatusCode.BadRequest
            },
            // ❌ right extension wrong content
            {
                new[]
                {
                    new FileSpec(
                        "module.7z",
                         new byte[]
                         {
                            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, // PNG signature
                            0x00, 0x00, 0x00, 0x0D,                         // IHDR length
                            0x49, 0x48, 0x44, 0x52,                         // "IHDR"
                            0x00, 0x00, 0x00, 0x01,                         // width = 1
                            0x00, 0x00, 0x00, 0x01,                         // height = 1
                            0x08,                                           // bit depth
                            0x06,                                           // color type RGBA
                            0x00,                                           // compression
                            0x00,                                           // filter
                            0x00,                                           // interlace
                            0x1F, 0x15, 0xC4, 0x89,                         // CRC

                            0x00, 0x00, 0x00, 0x0A,                         // IDAT length
                            0x49, 0x44, 0x41, 0x54,                         // "IDAT"
                            0x78, 0x9C,                                     // zlib header
                            0x63, 0x60, 0x00, 0x00, 0x00, 0x02, 0x00, 0x01, // compressed pixel
                            0xE5, 0x27, 0xD4, 0xA2,                         // CRC

                            0x00, 0x00, 0x00, 0x00,
                            0x49, 0x45, 0x4E, 0x44,                         // "IEND"
                            0xAE, 0x42, 0x60, 0x82                          // CRC
                         }
                    )
                },
                HttpStatusCode.BadRequest
            },

            // Example: mix of files (adjust expected codes to match your controller behavior)
            {
                new[]
                {
                    new FileSpec("module.7z", new byte[] { 0x37, 0x7A, 0xBC, 0xAE, 0x00 }),
                    new FileSpec("readme.txt", new byte[] { 0x01, 0x02 })
                },
                HttpStatusCode.BadRequest
            },
        };

    public static TheoryData<FileSpec[], HttpStatusCode> InstallZipModule_Cases =>
    new()
    {
            // ❌ wrong extension
            {
                new[]
                {
                    new FileSpec(
                        "module.png",
                        new byte[] { 0x50, 0x4B, 0x03, 0x04 } // zip header bytes
                    )
                },
                HttpStatusCode.BadRequest
            },
            // ❌ right extension wrong content
            {
                new[]
                {
                    new FileSpec(
                        "module.zip",
                         new byte[]
                         {
                            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, // PNG signature
                            0x00, 0x00, 0x00, 0x0D,                         // IHDR length
                            0x49, 0x48, 0x44, 0x52,                         // "IHDR"
                            0x00, 0x00, 0x00, 0x01,                         // width = 1
                            0x00, 0x00, 0x00, 0x01,                         // height = 1
                            0x08,                                           // bit depth
                            0x06,                                           // color type RGBA
                            0x00,                                           // compression
                            0x00,                                           // filter
                            0x00,                                           // interlace
                            0x1F, 0x15, 0xC4, 0x89,                         // CRC

                            0x00, 0x00, 0x00, 0x0A,                         // IDAT length
                            0x49, 0x44, 0x41, 0x54,                         // "IDAT"
                            0x78, 0x9C,                                     // zlib header
                            0x63, 0x60, 0x00, 0x00, 0x00, 0x02, 0x00, 0x01, // compressed pixel
                            0xE5, 0x27, 0xD4, 0xA2,                         // CRC

                            0x00, 0x00, 0x00, 0x00,
                            0x49, 0x45, 0x4E, 0x44,                         // "IEND"
                            0xAE, 0x42, 0x60, 0x82                          // CRC
                         }
                    )
                },
                HttpStatusCode.BadRequest
            },

            // Example: mix of files (adjust expected codes to match your controller behavior)
            {
                new[]
                {
                    new FileSpec("module.zip",   
                        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestFiles", "TestModule_1.0.0.zip"))
                    ),
                    new FileSpec("readme.txt", new byte[] { 0x01, 0x02 })
                },
                HttpStatusCode.PartialContent
            },
    };

    [Fact]
    public async Task Get_ReturnsOk_WithInstalledModules()
    {
        // Arrange
        var mockService = new Mock<IInstalledModuleService>();
        var mockLimiter = new ZipProcessingLimiter(1);
        var mockEnv = new Mock<IWebHostEnvironment>();

        mockService.Setup(s => s.GetAllInstalledModulesAsync())
            .ReturnsAsync(new List<InstalledModule>
            {
                new InstalledModule(
                    Guid.NewGuid(),                // Id
                    "TestModule",                  // Name
                    new Version(1, 0, 0, 0),       // Version
                    "Test Author",                 // Author
                    "Test Description",            // Description
                    true,                          // IsEnabled
                    "TestCategory",                // Category
                    "TestAssembly.dll",            // AssemblyName
                    "TestNamespace",               // Namespace
                    "TestPath",                    // Path
                    DateTime.UtcNow                // InstalledAt
                )
            });
        var zipMock = new Mock<IZipExtractor>();
        var sevenZMock = new Mock<ISevenZExtractor>();

        zipMock
            .Setup(x => x.ExtractFolderAsync(
                It.IsAny<ZipArchive>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        sevenZMock
            .Setup(x => x.ExtractFolderAsync(
                It.IsAny<SevenZipArchive>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);


        var controller = new InstalledModuleController(mockService.Object, mockLimiter, 
            zipMock.Object, sevenZMock.Object, mockEnv.Object);

        // Act
        var result = await controller.Get();

        // Assert
        var okResult = Assert.IsType<OkObjectResult>(result);
        Assert.NotNull(okResult.Value);
    }

    [Fact]
    public async Task InstallModule_ReturnsOk_WhenModuleIsInstalled()
    {
        // Arrange
        var mockService = new Mock<IInstalledModuleService>();
        var mockLimiter = new ZipProcessingLimiter(1);
        var mockEnv = new Mock<IWebHostEnvironment>();
        var mockFile = new Mock<IFormFile>();
        var moduleId = Guid.NewGuid();
        var module = new InstalledModule(
            moduleId,
            "TestModule",
            new Version(1, 0, 0, 0),
            "Test Author",
            "Test Description",
            true,
            "TestCategory",
            "TestAssembly.dll",
            "TestNamespace",
            "TestPath",
            DateTime.UtcNow
        );
        var zipMock = new Mock<IZipExtractor>();
        var sevenZMock = new Mock<ISevenZExtractor>();

        zipMock
            .Setup(x => x.ExtractFolderAsync(
                It.IsAny<ZipArchive>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        sevenZMock
            .Setup(x => x.ExtractFolderAsync(
                It.IsAny<SevenZipArchive>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Setup the service to return true for install
        mockService.Setup(s => s.InstallModuleAsync(It.IsAny<InstalledModule>()))
            .ReturnsAsync(true);

        // Setup the file mock (simulate a zip file upload)
        // Stream that is reading a physical file from disk
        var filePath = Path.Combine(AppContext.BaseDirectory, "TestFiles", "TestModule_1.0.0.zip");
        var files = new List<IFormFile>();
        var stream = File.OpenRead(filePath);

        var formFile = new FormFile(
            baseStream: stream,
            baseStreamOffset: 0,
            length: stream.Length,
            name: "files",                   // form field name
            fileName: Path.GetFileName(filePath))
        {
            Headers = new HeaderDictionary(),
            ContentType = "application/octet-stream"
        };

        files.Add(formFile);

        var controller = new InstalledModuleController(mockService.Object, mockLimiter, 
                zipMock.Object, sevenZMock.Object, mockEnv.Object);

        // Act
        var result = await controller.InstallModule(files, CancellationToken.None);

        // Assert
        var okResult = Assert.IsType<OkObjectResult>(result);
        Assert.NotNull(okResult.Value);
    }

    [Fact]
    public async Task InstallSevenZipModule_ReturnsOk_WhenModuleIsInstalled()
    {
        // Arrange
        var mockService = new Mock<IInstalledModuleService>();
        var mockLimiter = new ZipProcessingLimiter(1);
        var mockEnv = new Mock<IWebHostEnvironment>();
        var mockFile = new Mock<IFormFile>();
        var moduleId = Guid.NewGuid();
        var module = new InstalledModule(
            moduleId,
            "TestModule",
            new Version(1, 0, 0, 0),
            "Test Author",
            "Test Description",
            true,
            "TestCategory",
            "TestAssembly.dll",
            "TestNamespace",
            "TestPath",
            DateTime.UtcNow
        );
        var zipMock = new Mock<IZipExtractor>();
        var sevenZMock = new Mock<ISevenZExtractor>();

        zipMock
            .Setup(x => x.ExtractFolderAsync(
                It.IsAny<ZipArchive>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        sevenZMock
            .Setup(x => x.ExtractFolderAsync(
                It.IsAny<SevenZipArchive>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Setup the service to return true for install
        mockService.Setup(s => s.InstallModuleAsync(It.IsAny<InstalledModule>()))
            .ReturnsAsync(true);

        // Stream that is reading a physical file from disk
        var filePath = Path.Combine(AppContext.BaseDirectory, "TestFiles", "TestModule_1.0.0.7z");

        var files = new List<IFormFile>();
        var stream = File.OpenRead(filePath);

        var formFile = new FormFile(
            baseStream: stream,
            baseStreamOffset: 0,
            length: stream.Length,
            name: "files",                   // form field name
            fileName: Path.GetFileName(filePath))
        {
            Headers = new HeaderDictionary(),
            ContentType = "application/octet-stream"
        };

        files.Add(formFile);

        var controller = new InstalledModuleController(mockService.Object, mockLimiter, 
                zipMock.Object, sevenZMock.Object, mockEnv.Object);

        // Act
        var result = await controller.InstallSevenZipModule(files, CancellationToken.None);

        // Assert
        var okResult = Assert.IsType<OkObjectResult>(result);
        Assert.NotNull(okResult.Value);
    }

    [Fact]
    public async Task InstallSevenZipModule_ZeroValidFiles_WhenModuleIsInstalled()
    {
        // Arrange
        var mockService = new Mock<IInstalledModuleService>();
        var mockLimiter = new ZipProcessingLimiter(1);
        var mockEnv = new Mock<IWebHostEnvironment>();
        var mockFile = new Mock<IFormFile>();
        var moduleId = Guid.NewGuid();
        var module = new InstalledModule(
            moduleId,
            "TestModule",
            new Version(1, 0, 0, 0),
            "Test Author",
            "Test Description",
            true,
            "TestCategory",
            "TestAssembly.dll",
            "TestNamespace",
            "TestPath",
            DateTime.UtcNow
        );
        var zipMock = new Mock<IZipExtractor>();
        var sevenZMock = new Mock<ISevenZExtractor>();

        zipMock
            .Setup(x => x.ExtractFolderAsync(
                It.IsAny<ZipArchive>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        sevenZMock
            .Setup(x => x.ExtractFolderAsync(
                It.IsAny<SevenZipArchive>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Setup the service to return true for install
        mockService.Setup(s => s.InstallModuleAsync(It.IsAny<InstalledModule>()))
            .ReturnsAsync(true);

        // Setup the file mock (simulate a 7z file upload)
        var content = new byte[] { 0x37, 0x7A, 0xBC, 0xAE }; // 7z header
        var stream = new MemoryStream(content);
        mockFile.Setup(f => f.OpenReadStream()).Returns(stream);
        mockFile.Setup(f => f.FileName).Returns("module.png");
        mockFile.Setup(f => f.Length).Returns(content.Length);

        var controller = new InstalledModuleController(mockService.Object, mockLimiter, 
                zipMock.Object, sevenZMock.Object, mockEnv.Object);

        // Act
        var result = await controller.InstallSevenZipModule(new List<IFormFile> { mockFile.Object }, CancellationToken.None);

        // Assert
        var contentResult = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal(contentResult.StatusCode, (int)HttpStatusCode.BadRequest);
    }

    [Theory]
    [MemberData(nameof(InstallSevenZipModule_Cases))]
    public async Task InstallSevenZipModule_SevenZip_ReturnsExpectedStatusCode(FileSpec[] files, HttpStatusCode expectedStatus)
    {
        // Arrange
        var mockService = new Mock<IInstalledModuleService>();
        var mockLimiter = new ZipProcessingLimiter(1);
        var mockEnv = new Mock<IWebHostEnvironment>();

        var zipMock = new Mock<IZipExtractor>();
        var sevenZMock = new Mock<ISevenZExtractor>();

        zipMock
            .Setup(x => x.ExtractFolderAsync(
                It.IsAny<ZipArchive>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        sevenZMock
            .Setup(x => x.ExtractFolderAsync(
                It.IsAny<SevenZipArchive>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        mockService
            .Setup(s => s.InstallModuleAsync(It.IsAny<InstalledModule>()))
            .ReturnsAsync(true);

        var controller = new InstalledModuleController(
            mockService.Object,
            mockLimiter,
            zipMock.Object,
            sevenZMock.Object,
            mockEnv.Object);

        // Build the IFormFile list from the theory data
        var formFiles = files.Select(BuildFormFile).ToList();

        // Act
        var result = await controller.InstallSevenZipModule(formFiles, CancellationToken.None);

        // Assert
        var objectResult = (ObjectResult) result;
        Assert.Equal((int)expectedStatus, objectResult.StatusCode);
    }

    [Theory]
    [MemberData(nameof(InstallZipModule_Cases))]
    public async Task InstallZipModule_Zip_ReturnsExpectedStatusCode(FileSpec[] files, HttpStatusCode expectedStatus)
    {
        // Arrange
        var mockService = new Mock<IInstalledModuleService>();
        var mockLimiter = new ZipProcessingLimiter(1);
        var mockEnv = new Mock<IWebHostEnvironment>();

        var zipMock = new Mock<IZipExtractor>();
        var sevenZMock = new Mock<ISevenZExtractor>();

        zipMock
            .Setup(x => x.ExtractFolderAsync(
                It.IsAny<ZipArchive>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        sevenZMock
            .Setup(x => x.ExtractFolderAsync(
                It.IsAny<SevenZipArchive>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        mockService
            .Setup(s => s.InstallModuleAsync(It.IsAny<InstalledModule>()))
            .ReturnsAsync(true);

        var controller = new InstalledModuleController(
            mockService.Object,
            mockLimiter,
            zipMock.Object,
            sevenZMock.Object,
            mockEnv.Object);

        // Build the IFormFile list from the theory data
        var formFiles = files.Select(BuildFormFile).ToList();

        // Act
        var result = await controller.InstallModule(formFiles, CancellationToken.None);

        // Assert
        var objectResult = result switch
        {
            OkObjectResult ok => ok,
            BadRequestObjectResult bad => bad,
            _ => (ObjectResult)result,
        };
        Assert.Equal((int)expectedStatus, objectResult.StatusCode);
    }

    private static IFormFile BuildFormFile(FileSpec spec)
    {
        var fileMock = new Mock<IFormFile>();

        // IMPORTANT: OpenReadStream is often called more than once; return a NEW stream each time
        fileMock.Setup(f => f.OpenReadStream())
                .Returns(() => new MemoryStream(spec.Content, writable: false));
        fileMock.Setup(f => f.CopyToAsync(It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
                .Returns<Stream, CancellationToken>((stream, ct) =>
                {
                    using var source = new MemoryStream(spec.Content, writable: false);
                    return source.CopyToAsync(stream, 81920, ct);
                });

        fileMock.SetupGet(f => f.FileName).Returns(spec.FileName);
        fileMock.SetupGet(f => f.Length).Returns(spec.Content.Length);

        // Optional but sometimes useful for model binding / logging
        fileMock.SetupGet(f => f.Name).Returns("moduleFiles");
        fileMock.SetupGet(f => f.ContentType).Returns("application/octet-stream");

        return fileMock.Object;
    }
}
