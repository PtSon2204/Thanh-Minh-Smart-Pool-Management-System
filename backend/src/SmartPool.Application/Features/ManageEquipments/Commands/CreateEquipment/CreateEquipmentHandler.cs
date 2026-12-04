using SmartPool.Application.Features.ManageEquipments;
using SmartPool.Application.Features.ManageEquipments.DTOs;
using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using MediatR;
using SmartPool.Application.Features.ManageEquipments.Queries.GetEquipments;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Domain.Entities;
using SmartPool.Domain.Enums;
using SmartPool.Application.Interfaces.Services;

namespace SmartPool.Application.Features.ManageEquipments.Commands.CreateEquipment;

public sealed class CreateEquipmentHandler(
    IEquipmentOperations equipmentOperations,
    IValidator<CreateEquipmentCommand> validator,
    TimeProvider timeProvider,
    ICameraService? cameras = null) : IRequestHandler<CreateEquipmentCommand, EquipmentListItem>
{
    public async Task<EquipmentListItem> Handle(CreateEquipmentCommand request, CancellationToken cancellationToken)
    {
        await validator.ValidateAndThrowAsync(request, cancellationToken);
        var name = request.Name.Trim();
        var location = string.IsNullOrWhiteSpace(request.Location) ? null : request.Location.Trim();
        var category = request.Category.Trim();
        var isRtspCamera = CameraMetadata.IsCamera(category) && request.CameraConnection?.Protocol != "Browser";
        if (isRtspCamera)
        {
            if (cameras == null)
                throw new CameraConnectionException("NotConfigured", "Dịch vụ camera chưa được cấu hình.");
            var identity = await cameras.GetIdentityAsync(request.CameraConnection!, cancellationToken);
            if (await equipmentOperations.CameraExistsAsync(identity, cancellationToken))
                throw new CameraConnectionException("Duplicate", "Camera này đã được đăng ký trong hệ thống.");
        }
        if (await equipmentOperations.ExistsByNameAsync(name, location, null, cancellationToken))
            throw new ValidationException([new ValidationFailure(nameof(request.Name), "Tên thiết bị đã tồn tại trong khu vực này.")]);

        var browser = CameraMetadata.IsCamera(category) && request.CameraConnection?.Protocol == "Browser";
        var now = timeProvider.GetUtcNow().UtcDateTime;

        var priority = string.IsNullOrWhiteSpace(request.PriorityLevel)
            ? EquipmentPriorityLevels.Normal
            : EquipmentPriorityLevels.All.FirstOrDefault(p => string.Equals(p, request.PriorityLevel.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? EquipmentPriorityLevels.Normal;

        var equipment = new Equipment
        {
            Id = Guid.NewGuid(), Name = name, Category = category,
            PriorityLevel = priority,
            Location = location,
            Metadata = request.Metadata is { ValueKind: not JsonValueKind.Null and not JsonValueKind.Undefined } metadata
                ? metadata.GetRawText() : null,
            Status = EquipmentStatuses.Active, IsDeleted = false, CreatedAt = now, UpdatedAt = now
        };
        if (isRtspCamera)
        {
            // Network work finishes BEFORE opening the short database transaction.
            await using var registration = await cameras!.PrepareAsync(request.CameraConnection!, cancellationToken);
            equipment.Metadata = CameraMetadata.Pack(registration, equipment.Metadata);
            await equipmentOperations.RegisterCameraAsync(equipment, registration.Identity, () => registration.Publish(equipment.Id), cancellationToken);
            registration.Confirm();
        }
        else
        {
            if (browser) equipment.Metadata = CameraMetadata.PackBrowser(equipment.Metadata);
            await equipmentOperations.AddAsync(equipment, cancellationToken);
        }
        return new EquipmentListItem
        {
            Id = equipment.Id, Name = equipment.Name, Category = equipment.Category,
            PriorityLevel = equipment.PriorityLevel ?? EquipmentPriorityLevels.Normal,
            Location = equipment.Location,
            Metadata = CameraMetadata.PublicSpecifications(equipment.Metadata), Status = equipment.Status, NextMaintenanceDate = null,
            CameraSource = CameraMetadata.IsCamera(category) ? browser ? "Browser" : "RTSP" : null,
            CameraConnection = CameraMetadata.IsCamera(category) && !browser ? cameras!.GetStatus(equipment.Id) : null
        };
    }
}
