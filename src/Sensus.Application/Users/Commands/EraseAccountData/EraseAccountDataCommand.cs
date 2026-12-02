using MediatR;
using Microsoft.Extensions.Logging;
using Sensus.Application.Common.Interfaces;
using Sensus.Application.Offers;
using Sensus.Application.Users.Commands.CloseAccountContent;
using Sensus.Application.Users.Common;
using Sensus.Domain.Common;
using Sensus.Domain.Entities;
using Sensus.Domain.Repositories;

namespace Sensus.Application.Users.Commands.EraseAccountData;

/// <summary>
/// Cascada de borrado físico de una cuenta ya bloqueada (Spec 064, FR-064-02 a FR-064-04 y FR-064-08).
/// La usan la baja en línea y la purga programada de recuperación; es idempotente.
/// </summary>
public sealed record EraseAccountDataCommand(Guid UserId) : IRequest<Result>;

public sealed class EraseAccountDataCommandHandler : IRequestHandler<EraseAccountDataCommand, Result>
{
    private readonly IUserRepository _userRepository;
    private readonly IComercioRepository _comercioRepository;
    private readonly IProfileImageStorage _imageStorage;
    private readonly ICdnCacheInvalidator _cdnCacheInvalidator;
    private readonly IAccountDataEraser _dataEraser;
    private readonly ISender _sender;
    private readonly ICacheService? _cacheService;
    private readonly IAiConversationRepository? _conversationRepository;
    private readonly IAiMessageRepository? _messageRepository;
    private readonly IAiTraceLogRepository? _traceLogRepository;
    private readonly INotificationLocationRepository? _notificationLocations;
    private readonly IUserInterestsRepository? _userInterestsRepository;
    private readonly IOfferInteractionRecorder? _offerInteractionRecorder;
    private readonly IFriendRequestRepository? _friendRequestRepository;
    private readonly ILogger<EraseAccountDataCommandHandler>? _logger;
    private readonly ICorrelationIdAccessor? _correlationIdAccessor;

    public EraseAccountDataCommandHandler(
        IUserRepository userRepository,
        IComercioRepository comercioRepository,
        IProfileImageStorage imageStorage,
        ICdnCacheInvalidator cdnCacheInvalidator,
        IAccountDataEraser dataEraser,
        ISender sender,
        ICacheService? cacheService = null,
        IAiConversationRepository? conversationRepository = null,
        IAiMessageRepository? messageRepository = null,
        IAiTraceLogRepository? traceLogRepository = null,
        INotificationLocationRepository? notificationLocations = null,
        IUserInterestsRepository? userInterestsRepository = null,
        IOfferInteractionRecorder? offerInteractionRecorder = null,
        IFriendRequestRepository? friendRequestRepository = null,
        ILogger<EraseAccountDataCommandHandler>? logger = null,
        ICorrelationIdAccessor? correlationIdAccessor = null)
    {
        _userRepository = userRepository;
        _comercioRepository = comercioRepository;
        _imageStorage = imageStorage;
        _cdnCacheInvalidator = cdnCacheInvalidator;
        _dataEraser = dataEraser;
        _sender = sender;
        _cacheService = cacheService;
        _conversationRepository = conversationRepository;
        _messageRepository = messageRepository;
        _traceLogRepository = traceLogRepository;
        _notificationLocations = notificationLocations;
        _userInterestsRepository = userInterestsRepository;
        _offerInteractionRecorder = offerInteractionRecorder;
        _friendRequestRepository = friendRequestRepository;
        _logger = logger;
        _correlationIdAccessor = correlationIdAccessor;
    }

    public async Task<Result> Handle(EraseAccountDataCommand request, CancellationToken cancellationToken)
    {
        Guid userId = request.UserId;
        if (userId == Guid.Empty)
        {
            return Result.Failure(Error.Validation("User.InvalidId", "Identificador de usuario inválido."));
        }

        User? user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        if (user is not null && !user.IsDeleted)
        {
            // Defensa en profundidad: la cascada nunca borra una cuenta que no fue bloqueada antes (FR-064-01).
            return Result.Failure(Error.Conflict("User.NotLocked", "La cuenta debe bloquearse antes de borrarse."));
        }

        if (!string.IsNullOrWhiteSpace(user?.FotoPerfilUrl))
        {
            await _imageStorage.DeleteImageAsync(user.FotoPerfilUrl, cancellationToken);
            await _cdnCacheInvalidator.InvalidateAsync(user.FotoPerfilUrl, cancellationToken);
        }

        // Spec 061: anonimiza contenido público, cancela apartados y copia la auditoría antes de borrar.
        Result<CloseAccountContentResult> closeResult =
            await _sender.Send(new CloseAccountContentCommand(userId), cancellationToken);
        if (closeResult.IsFailure)
        {
            return Result.Failure(closeResult.Error);
        }

        Comercio? comercio = await _comercioRepository.GetByUsuarioIdAsync(userId, cancellationToken);
        await _comercioRepository.DeleteByUsuarioIdAsync(userId, cancellationToken);

        if (_conversationRepository is not null)
        {
            await _conversationRepository.PurgeAllByUserIdAsync(userId, cancellationToken);
        }

        if (_messageRepository is not null)
        {
            await _messageRepository.PurgeAllByUserIdAsync(userId, cancellationToken);
        }

        if (_traceLogRepository is not null)
        {
            await _traceLogRepository.PurgeAllByUserIdAsync(userId, cancellationToken);
        }

        if (_notificationLocations is not null)
        {
            await _notificationLocations.DeleteAsync(userId, cancellationToken);
        }

        if (_friendRequestRepository is not null)
        {
            await _friendRequestRepository.DeleteAllByUserAsync(userId, cancellationToken);
        }

        if (_userInterestsRepository is not null)
        {
            await _userInterestsRepository.DeleteByUserIdAsync(userId, cancellationToken);
        }

        if (_offerInteractionRecorder is not null)
        {
            await _offerInteractionRecorder.PurgeByUserAsync(userId, cancellationToken);
        }

        AccountErasureSummary summary = await _dataEraser.EraseAsync(userId, comercio?.Id, cancellationToken);

        // El documento de usuario se borra al final: si algo falla antes, la cuenta sigue bloqueada y la
        // purga programada reintenta la cascada completa (FR-064-05).
        await _userRepository.DeleteAsync(userId, cancellationToken);

        if (_cacheService is not null)
        {
            await _cacheService.RemoveAsync(FeedCacheKeys.Affinity(userId), cancellationToken);
            await _cacheService.InvalidateJwtSessionAsync(userId, _logger, cancellationToken);
        }

        _logger?.LogInformation(
            "SecurityAudit AccountErased UserId={UserId} Deleted={Deleted} Unlinked={Unlinked} Result=Success CorrelationId={CorrelationId}",
            userId,
            summary.DeletedDocuments,
            summary.UnlinkedDocuments,
            _correlationIdAccessor?.CorrelationId ?? "unknown");

        return Result.Success();
    }
}
