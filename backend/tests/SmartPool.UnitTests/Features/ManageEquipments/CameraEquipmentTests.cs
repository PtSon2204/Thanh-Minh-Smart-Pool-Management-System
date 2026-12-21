using SmartPool.Application.Features.ManageEquipments.Cameras;
using SmartPool.Application.Features.ManageEquipments;
using System.Linq.Expressions;
using FluentValidation;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;
using SmartPool.Application.Features.ManageEquipments.Commands.CreateEquipment;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure.Cameras;
using SmartPool.Infrastructure;

namespace SmartPool.UnitTests.Features.ManageEquipments;

public sealed class CameraEquipmentTests
{
    [Theory]
    [InlineData("CAM-UT-002-01", 0, 100)]
    [InlineData("CAM-UT-002-02", 60000, 2000)]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public void GetReconnectDelay_Simulator_ClampsConfiguredDelay(string testCaseId, int milliseconds, int expected)
    {
        _ = testCaseId;
        var options = new CameraOptions
        {
            ReconnectDelaySeconds = 7,
            SimulatorReconnectDelayMilliseconds = milliseconds
        };
        Assert.Equal(TimeSpan.FromMilliseconds(expected), options.GetReconnectDelay(true));
    }

    [Fact(DisplayName = "CAM-UT-003-01 | GetReconnectDelay_SimulatorDefaults_Uses250Milliseconds")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "CAM-UT-003-01")]
    public void GetReconnectDelay_SimulatorDefaults_Uses250Milliseconds()
    {
        var options = new CameraOptions
        {
            ReconnectDelaySeconds = 7
        };
        Assert.Equal(TimeSpan.FromMilliseconds(250), options.GetReconnectDelay(true));
    }

    [Fact(DisplayName = "CAM-UT-004-01 | GetReconnectDelay_PhysicalCamera_UsesConfiguredSeconds")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "CAM-UT-004-01")]
    public void GetReconnectDelay_PhysicalCamera_UsesConfiguredSeconds()
    {
        var options = new CameraOptions
        {
            ReconnectDelaySeconds = 7
        };
        Assert.Equal(TimeSpan.FromSeconds(7), options.GetReconnectDelay(false));
    }

    [Theory]
    [InlineData("CAM-UT-005-01", true)]
    [InlineData("CAM-UT-005-02", false)]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public async Task ViewConfiguration_EnablesFastRetryOnlyForSimulatorSession(string testCaseId, bool simulator)
    {
        _ = testCaseId;
        var id = Guid.NewGuid();
        var equipment = new Mock<IEquipmentOperations>();
        equipment.Setup(x => x.GetByIdAsync(id, It.IsAny<CancellationToken>())).ReturnsAsync(new Equipment { Id = id, Category = "Camera", Status = "Active" });
        var streams = new Mock<ICameraStreamService>();
        streams.Setup(x => x.GetConfiguration()).Returns(new CameraWebRtcConfiguration([]));
        var cameras = new Mock<ICameraService>();
        cameras.Setup(x => x.GetStatus(id)).Returns(new CameraConnectionStatus("Connecting", null) { AnalysisSession = simulator ? "simulator-session" : null });
        var handler = new SmartPool.Application.Features.ManageEquipments.Queries.GetCameraViewConfig.GetCameraViewConfigHandler(equipment.Object, streams.Object, cameras.Object);
        var result = await handler.Handle(new(id), default);
        Assert.Equal(simulator, result.FastReconnect);
    }

    [Theory]
    [InlineData("CAM-UT-006-01", "Production", false)]
    [InlineData("CAM-UT-006-02", "Staging", false)]
    [InlineData("CAM-UT-006-03", "Development", true)]
    [InlineData("CAM-UT-006-04", "Testing", true)]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public void SimulatorEndpoint_RequiresDevelopmentOrTesting(string testCaseId, string environment, bool allowed)
    {
        _ = testCaseId;
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["JwtSettings:SecretKey"] = "simulator-options-test-signing-key-32-bytes", ["CloudinarySettings:CloudName"] = "test", ["CloudinarySettings:ApiKey"] = "test", ["CloudinarySettings:ApiSecret"] = "test" }).Build();
        var services = new ServiceCollection();
        var host = new Mock<IHostEnvironment>();
        host.SetupGet(x => x.EnvironmentName).Returns(environment);
        services.AddSingleton(host.Object);
        services.AddLogging();
        services.AddInfrastructureServices(config);
        // Không khởi tạo key-encryption certificate phụ thuộc OS trong test validation options.
        services.Configure<CameraOptions>(camera => camera.AllowedEndpoints = [new() { Host = "127.0.0.1", Port = 8554, Simulator = true }]);
        using var provider = services.BuildServiceProvider();
        if (allowed)
            Assert.True(provider.GetRequiredService<IOptions<CameraOptions>>().Value.AllowedEndpoints.Single().Simulator);
        else
            Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<CameraOptions>>().Value);
    }

    [Fact(DisplayName = "CAM-UT-007-01 | Simulator_DistinguishesStreamsAndKeepsCredentialFreeRtsp")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "CAM-UT-007-01")]
    public async Task Simulator_DistinguishesStreamsAndKeepsCredentialFreeRtsp()
    {
        var policy = new CameraAddressPolicy(Options.Create(new CameraOptions { AllowedEndpoints = [new() { Host = "127.0.0.1", Port = 8554, Simulator = true }] }));
        var first = await policy.ValidateAsync(new() { StreamUrl = "rtsp://127.0.0.1:8554/pool1" }, default);
        var second = await policy.ValidateAsync(new() { StreamUrl = "rtsp://127.0.0.1:8554/pool2" }, default);
        var repeated = await policy.ValidateAsync(new() { StreamUrl = "rtsp://127.0.0.1:8554/pool1" }, default);
        Assert.True(first.Simulator);
        Assert.NotEqual(first.Identity, second.Identity);
        Assert.Equal(first.Identity, repeated.Identity);
        Assert.Empty(first.Uri.UserInfo);
    }

    [Fact(DisplayName = "CAM-UT-008-01 | PhysicalCamera_KeepsExistingIdentityAndDoesNotEnableSimulatorReset")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "CAM-UT-008-01")]
    public async Task PhysicalCamera_KeepsExistingIdentityAndDoesNotEnableSimulatorReset()
    {
        var policy = new CameraAddressPolicy(Options.Create(new CameraOptions { AllowedEndpoints = [new() { Host = "127.0.0.1", Port = 554 }] }));
        var target = await policy.ValidateAsync(new() { StreamUrl = "rtsp://127.0.0.1/live" }, default);
        var expected = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("127.0.0.1:554")));
        Assert.Equal(expected, target.Identity);
        Assert.False(target.Simulator);
    }

    [Theory]
    [InlineData("CAM-UT-009-01", "rtsp://127.0.0.1:80/live", "RTSP")]
    [InlineData("CAM-UT-009-02", "rtsp://127.0.0.2:554/live", "RTSP")]
    [InlineData("CAM-UT-009-03", "rtsp://user:password@127.0.0.1:554/live", "RTSP")]
    [InlineData("CAM-UT-009-04", "http://127.0.0.1:554/live", "HTTP")]
    [InlineData("CAM-UT-009-05", "file:///etc/passwd", "RTSP")]
    [InlineData("CAM-UT-009-06", "rtsp://169.254.169.254:554/live", "RTSP")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public async Task AddressPolicy_RejectsTargetsOutsideApprovedEndpointOrProtocol(string testCaseId, string url, string protocol)
    {
        _ = testCaseId;
        var policy = new CameraAddressPolicy(Options.Create(new CameraOptions { AllowedEndpoints = [new() { Host = "127.0.0.1", Port = 554 }] }));
        await Assert.ThrowsAsync<CameraConnectionException>(() => policy.ValidateAsync(new() { StreamUrl = url, Protocol = protocol }, CancellationToken.None));
    }

    [Fact(DisplayName = "CAM-UT-010-01 | ValidateAddress_NoAllowlist_RejectsLoopback")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "CAM-UT-010-01")]
    public async Task ValidateAddress_NoAllowlist_RejectsLoopback()
    {
        await Assert.ThrowsAsync<CameraConnectionException>(() => new CameraAddressPolicy(Options.Create(new CameraOptions())).ValidateAsync(new() { StreamUrl = "rtsp://127.0.0.1:554/live" }, CancellationToken.None));
    }

    [Fact(DisplayName = "CAM-UT-011-01 | ValidateAddress_UnpinnedHostname_RejectsHostname")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "CAM-UT-011-01")]
    public async Task ValidateAddress_UnpinnedHostname_RejectsHostname()
    {
        await Assert.ThrowsAsync<CameraConnectionException>(() => new CameraAddressPolicy(Options.Create(new CameraOptions { AllowedEndpoints = [new() { Host = "localhost" }] })).ValidateAsync(new() { StreamUrl = "rtsp://localhost:554/live" }, CancellationToken.None));
    }

    [Fact(DisplayName = "CAM-UT-012-01 | ValidateCamera_MissingCameraConfiguration_RejectsRequest")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "CAM-UT-012-01")]
    public void ValidateCamera_MissingCameraConfiguration_RejectsRequest()
    {
        var validator = new CreateEquipmentValidator();
        Assert.False(validator.Validate(new CreateEquipmentCommand { Name = "Camera", Category = "Camera" }).IsValid);
    }

    [Fact(DisplayName = "CAM-UT-013-01 | ValidateCamera_CameraConfigurationOnPump_RejectsRequest")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "CAM-UT-013-01")]
    public void ValidateCamera_CameraConfigurationOnPump_RejectsRequest()
    {
        var validator = new CreateEquipmentValidator();
        Assert.False(validator.Validate(new CreateEquipmentCommand { Name = "Pump", Category = "Pump", CameraConnection = new() }).IsValid);
    }

    [Fact(DisplayName = "CAM-UT-014-01 | ValidateCamera_LowercaseCameraCategory_AcceptsRequest")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "CAM-UT-014-01")]
    public void ValidateCamera_LowercaseCameraCategory_AcceptsRequest()
    {
        var validator = new CreateEquipmentValidator();
        Assert.True(validator.Validate(new CreateEquipmentCommand { Name = "Camera", Category = "camera", CameraConnection = new() { StreamUrl = "rtsp://127.0.0.1:554/live" } }).IsValid);
    }

    [Fact(DisplayName = "CAM-UT-015-01 | ValidateCamera_CredentialsInStreamUrl_RejectsRequest")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "CAM-UT-015-01")]
    public void ValidateCamera_CredentialsInStreamUrl_RejectsRequest()
    {
        var validator = new CreateEquipmentValidator();
        Assert.False(validator.Validate(new CreateEquipmentCommand { Name = "Camera", Category = "Camera", CameraConnection = new() { StreamUrl = "rtsp://user:password@127.0.0.1:554/live" } }).IsValid);
    }

    [Theory]
    [InlineData("CAM-UT-016-01", "{\"camera\":{\"password\":\"secret\"}}")]
    [InlineData("CAM-UT-016-02", "{\"url\":\"rtsp://user:secret@127.0.0.1/live\"}")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public void Validator_KeepsCredentialsOutOfPublicSpecifications(string testCaseId, string json)
    {
        _ = testCaseId;
        var command = new CreateEquipmentCommand
        {
            Name = "Camera",
            Category = "Camera",
            CameraConnection = new()
            {
                StreamUrl = "rtsp://127.0.0.1/live"
            },
            Metadata = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(json)
        };
        Assert.Contains(new CreateEquipmentValidator().Validate(command).Errors, x => x.PropertyName == "Metadata");
    }

    [Fact(DisplayName = "CAM-UT-017-01 | CreateCamera_PersistedRegistration_ConfirmsAndPublishes")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "CAM-UT-017-01")]
    public async Task CreateCamera_PersistedRegistration_ConfirmsAndPublishes()
    {
        const bool storageFails = false;
        var operations = new Mock<IEquipmentOperations>();
        var cameras = new Mock<ICameraService>();
        var registration = new Mock<ICameraRegistration>();
        registration.SetupGet(x => x.Identity).Returns("identity");
        registration.SetupGet(x => x.ProtectedConfiguration).Returns("ciphertext");
        registration.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask);
        cameras.Setup(x => x.GetIdentityAsync(It.IsAny<CameraConnectionConfiguration>(), It.IsAny<CancellationToken>())).ReturnsAsync("identity");
        cameras.Setup(x => x.PrepareAsync(It.IsAny<CameraConnectionConfiguration>(), It.IsAny<CancellationToken>())).ReturnsAsync(registration.Object);
        cameras.Setup(x => x.GetStatus(It.IsAny<Guid>())).Returns(new CameraConnectionStatus("Connected", DateTimeOffset.UtcNow));
        Equipment? stored = null;
        operations.Setup(x => x.RegisterCameraAsync(It.IsAny<Equipment>(), "identity", It.IsAny<Action>(), It.IsAny<CancellationToken>())).Returns<Equipment, string, Action, CancellationToken>((entity, _, publish, _) =>
        {
            if (storageFails)
                throw new InvalidOperationException("storage unavailable");
            stored = entity;
            publish();
            return Task.CompletedTask;
        });
        var handler = new CreateEquipmentHandler(operations.Object, new CreateEquipmentValidator(), TimeProvider.System, cameras.Object);
        var command = new CreateEquipmentCommand
        {
            Name = "Camera",
            Category = "Camera",
            CameraConnection = new()
            {
                StreamUrl = "rtsp://127.0.0.1:554/live",
                Username = "test",
                Password = "secret"
            }
        };
        var response = await handler.Handle(command, CancellationToken.None);
        Assert.NotNull(stored);
        Assert.DoesNotContain("secret", stored.Metadata!);
        Assert.Null(response.Metadata);
        Assert.Equal("Active", response.Status);
        registration.Verify(x => x.Publish(response.Id), Times.Once);
        registration.Verify(x => x.Confirm(), Times.Once);
        registration.Verify(x => x.DisposeAsync(), Times.Once);
    }

    [Fact(DisplayName = "CAM-UT-017-02 | CreateCamera_StorageFailure_DisposesWithoutPublishing")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "CAM-UT-017-02")]
    public async Task CreateCamera_StorageFailure_DisposesWithoutPublishing()
    {
        var operations = new Mock<IEquipmentOperations>();
        var cameras = new Mock<ICameraService>();
        var registration = new Mock<ICameraRegistration>();
        registration.SetupGet(x => x.Identity).Returns("identity");
        registration.SetupGet(x => x.ProtectedConfiguration).Returns("ciphertext");
        registration.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask);
        cameras.Setup(x => x.GetIdentityAsync(It.IsAny<CameraConnectionConfiguration>(), It.IsAny<CancellationToken>())).ReturnsAsync("identity");
        cameras.Setup(x => x.PrepareAsync(It.IsAny<CameraConnectionConfiguration>(), It.IsAny<CancellationToken>())).ReturnsAsync(registration.Object);
        cameras.Setup(x => x.GetStatus(It.IsAny<Guid>())).Returns(new CameraConnectionStatus("Connected", DateTimeOffset.UtcNow));
        operations.Setup(x => x.RegisterCameraAsync(It.IsAny<Equipment>(), "identity", It.IsAny<Action>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("storage unavailable"));
        var handler = new CreateEquipmentHandler(operations.Object, new CreateEquipmentValidator(), TimeProvider.System, cameras.Object);
        var command = new CreateEquipmentCommand
        {
            Name = "Camera",
            Category = "Camera",
            CameraConnection = new()
            {
                StreamUrl = "rtsp://127.0.0.1:554/live",
                Username = "test",
                Password = "secret"
            }
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.Handle(command, CancellationToken.None));
        registration.Verify(x => x.Confirm(), Times.Never);
        registration.Verify(x => x.Publish(It.IsAny<Guid>()), Times.Never);
        registration.Verify(x => x.DisposeAsync(), Times.Once);
    }
}
