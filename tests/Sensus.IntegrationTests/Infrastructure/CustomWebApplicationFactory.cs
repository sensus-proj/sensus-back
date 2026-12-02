using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using Sensus.Application.Common.Interfaces;
using Sensus.Application.Common.Models;
using Sensus.Application.Common.Moderation;
using Sensus.Application.Common.Settings;
using Sensus.Application.Friends.DTOs;
using Sensus.Application.Friends.Queries.GetFriendsActivity;
using Sensus.Domain.Common;
using Sensus.Domain.Entities;
using Sensus.Domain.Enums;
using Sensus.Domain.Repositories;
using Sensus.Infrastructure.Persistence.Mongo;
using Sensus.Infrastructure.Services;
using Sensus.TestKit.Fakes;

namespace Sensus.IntegrationTests.Infrastructure;

public class CustomWebApplicationFactory : WebApplicationFactory<Program>
{
    public IUserRepository UserRepository { get; } = Substitute.For<IUserRepository>();
    public IComercioRepository ComercioRepository { get; } = Substitute.For<IComercioRepository>();
    public IOfferRepository OfferRepository { get; } = Substitute.For<IOfferRepository>();
    public IOfferClaimRepository OfferClaimRepository { get; } = Substitute.For<IOfferClaimRepository>();
    public IOfferViewRepository OfferViewRepository { get; } = Substitute.For<IOfferViewRepository>();
    public IPasswordResetTokenRepository PasswordResetTokenRepository { get; } = Substitute.For<IPasswordResetTokenRepository>();
    public InMemoryRefreshTokenRepository RefreshTokenRepository { get; } = new();
    public FakeProfileImageStorage FakeImageStorage { get; } = new();
    public FakeDateTimeProvider FakeClock { get; } = new();
    public FakeGeocodingService FakeGeocoding { get; } = new();
    public FakeEmailSender FakeEmailSender { get; } = new();
    public IMediaAssetRepository MediaAssetRepository { get; } = Substitute.For<IMediaAssetRepository>();
    public RecordingMetricsPublisher Metrics { get; } = new();
    public IAiConversationRepository AiConversationRepository { get; } = Substitute.For<IAiConversationRepository>();
    public IAiMessageRepository AiMessageRepository { get; } = Substitute.For<IAiMessageRepository>();
    public IAiTraceLogRepository AiTraceLogRepository { get; } = Substitute.For<IAiTraceLogRepository>();
    public IAiChatGateway FakeAiChatGateway { get; } = Substitute.For<IAiChatGateway>();
    public ITextModerationService TextModerationService { get; } = Substitute.For<ITextModerationService>();
    public IImageModerationService ImageModerationService { get; } = Substitute.For<IImageModerationService>();
    public IMediaStorage MediaStorage { get; } = Substitute.For<IMediaStorage>();
    public ICacheService CacheService { get; } = Substitute.For<ICacheService>();
    public IBudgetCounterStore BudgetCounterStore { get; } = Substitute.For<IBudgetCounterStore>();
    public ISanctionRepository SanctionRepository { get; } = Substitute.For<ISanctionRepository>();
    public IModerationAuditRepository ModerationAuditRepository { get; } = Substitute.For<IModerationAuditRepository>();
    public IDeviceRepository DeviceRepository { get; } = Substitute.For<IDeviceRepository>();
    public IUserInterestsRepository UserInterestsRepository { get; } = Substitute.For<IUserInterestsRepository>();
    public IOfferInteractionRecorder OfferInteractionRecorder { get; } = Substitute.For<IOfferInteractionRecorder>();
    public IUserAffinityReader UserAffinityReader { get; } = Substitute.For<IUserAffinityReader>();
    public IFeedSnapshotStore FeedSnapshotStore { get; } = Substitute.For<IFeedSnapshotStore>();
    public IFeedMetricsPublisher FeedMetricsPublisher { get; } = Substitute.For<IFeedMetricsPublisher>();
    public IOfferLikeRepository OfferLikeRepository { get; } = Substitute.For<IOfferLikeRepository>();
    public IOfferFavoriteRepository OfferFavoriteRepository { get; } = Substitute.For<IOfferFavoriteRepository>();
    public IStoreReviewRepository StoreReviewRepository { get; } = Substitute.For<IStoreReviewRepository>();
    public IFriendRequestRepository FriendRequestRepository { get; } = Substitute.For<IFriendRequestRepository>();
    public ISharedOfferRepository SharedOfferRepository { get; } = Substitute.For<ISharedOfferRepository>();
    public IFeedPostRepository FeedPostRepository { get; } = Substitute.For<IFeedPostRepository>();
    public IFeedCommentRepository FeedCommentRepository { get; } = Substitute.For<IFeedCommentRepository>();
    public IFeedPostVisibilityLookup FeedPostVisibilityLookup { get; } = Substitute.For<IFeedPostVisibilityLookup>();
    public IFeedPostLikeRepository FeedPostLikeRepository { get; } = Substitute.For<IFeedPostLikeRepository>();
    public IContentReportRepository ContentReportRepository { get; } = Substitute.For<IContentReportRepository>();
    public IReportTargetService ReportTargetService { get; } = Substitute.For<IReportTargetService>();
    public IOfferStatusHistoryRepository OfferStatusHistoryRepository { get; } = Substitute.For<IOfferStatusHistoryRepository>();
    public IMediaContentProxy MediaContentProxy { get; } = Substitute.For<IMediaContentProxy>();
    public ICdnCacheInvalidator CdnCacheInvalidator { get; } = Substitute.For<ICdnCacheInvalidator>();
    public ICommunityActivityReader CommunityActivityReader { get; } = Substitute.For<ICommunityActivityReader>();
    public ISavedOfferRepository SavedOfferRepository { get; } = Substitute.For<ISavedOfferRepository>();
    public IAccountDataEraser AccountDataEraser { get; } = Substitute.For<IAccountDataEraser>();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IModerationEvidenceStore>();
            services.AddSingleton(Substitute.For<IModerationEvidenceStore>());
            // Las pruebas nunca se conectan a un MongoDB real: se ignora cualquier cadena de conexión
            // que llegue por user-secrets o variables de entorno del equipo (AGENTS.md §11, FR-016-02).
            services.PostConfigure<MongoDbSettings>(settings => settings.ConnectionString = string.Empty);

            // Reemplazar servicios con fakes y mocks controlados para pruebas de integración
            services.RemoveAll<IUserRepository>();
            services.AddSingleton(UserRepository);

            services.RemoveAll<IComercioRepository>();
            services.AddSingleton(ComercioRepository);

            services.RemoveAll<IDeviceRepository>();
            services.AddSingleton(Substitute.For<IDeviceRepository>());

            services.RemoveAll<INotificationSettingsRepository>();
            services.AddSingleton(Substitute.For<INotificationSettingsRepository>());

            services.RemoveAll<INotificationLocationRepository>();
            services.AddSingleton(Substitute.For<INotificationLocationRepository>());

            services.RemoveAll<IMediaAssetRepository>();
            services.AddSingleton(MediaAssetRepository);

            services.RemoveAll<IRequestMetricsPublisher>();
            services.AddSingleton<IRequestMetricsPublisher>(Metrics);

            services.RemoveAll<IOfferRepository>();
            services.AddSingleton(OfferRepository);

            services.RemoveAll<IOfferClaimRepository>();
            services.AddSingleton(OfferClaimRepository);

            services.RemoveAll<IOfferViewRepository>();
            services.AddSingleton(OfferViewRepository);

            services.Configure<CloudinaryAccountSettings>(settings =>
                settings.CloudName = "sensus");

            services.Configure<ClaimCodeSettings>(settings =>
                settings.Secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));

            services.Configure<MfaSettings>(settings =>
            {
                settings.EncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                settings.Issuer = "Sensus";
                settings.StepUpWindowMinutes = 15;
                settings.ChallengeExpiryMinutes = 5;
                settings.MaxFailedAttempts = 5;
                settings.LockoutMinutes = 15;
            });

            services.RemoveAll<IPasswordResetTokenRepository>();
            services.AddSingleton(PasswordResetTokenRepository);

            services.RemoveAll<IRefreshTokenRepository>();
            services.AddSingleton<IRefreshTokenRepository>(RefreshTokenRepository);

            services.RemoveAll<IProfileImageStorage>();
            services.AddSingleton<IProfileImageStorage>(FakeImageStorage);

            services.RemoveAll<IDateTimeProvider>();
            services.AddSingleton<IDateTimeProvider>(FakeClock);

            services.RemoveAll<IGeocodingService>();
            services.AddSingleton<IGeocodingService>(FakeGeocoding);

            services.RemoveAll<IEmailSender>();
            services.AddSingleton<IEmailSender>(FakeEmailSender);

            // Sanciones (Spec 020): sin MongoDB real en los tests de endpoints; sin dispositivos que notificar
            services.RemoveAll<ISanctionRepository>();
            services.AddSingleton(SanctionRepository);

            DeviceRepository.GetActiveByUserAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns([]);
            services.RemoveAll<IDeviceRepository>();
            services.AddSingleton(DeviceRepository);

            // Sensi IA (Spec 046)
            services.RemoveAll<IAiConversationRepository>();
            services.AddSingleton(AiConversationRepository);

            services.RemoveAll<IAiMessageRepository>();
            services.AddSingleton(AiMessageRepository);

            services.RemoveAll<IAiTraceLogRepository>();
            services.AddSingleton(AiTraceLogRepository);

            services.RemoveAll<IAiChatGateway>();
            services.AddSingleton(FakeAiChatGateway);

            TextModerationService.ModerateTextAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(new TextModerationResult(true, Decision: "Approved"));
            TextModerationService.ModerateContentTextAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(new TextModerationResult(true, Decision: "Approved"));
            services.RemoveAll<ITextModerationService>();
            services.AddSingleton(TextModerationService);

            // Por defecto fail-closed, igual que el servicio real sin credenciales: los tests de
            // /media/moderate esperan "Quarantine". Los tests que necesitan aprobación lo sobrescriben.
            ImageModerationService.ModerateImageBytesAsync(
                    Arg.Any<byte[]>(),
                    Arg.Any<string>(),
                    Arg.Any<string?>(),
                    Arg.Any<CancellationToken>())
                .Returns(new ImageModerationResult(false, "No se pudo moderar la imagen.", null, "Quarantine"));
            services.RemoveAll<IImageModerationService>();
            services.AddSingleton(ImageModerationService);

            MediaStorage.UploadImageAsync(
                    Arg.Any<byte[]>(),
                    Arg.Any<string>(),
                    Arg.Any<Guid>(),
                    Arg.Any<CancellationToken>())
                .Returns(Result.Success(new MediaUploadResult(
                    $"posts/{Guid.NewGuid():N}",
                    "https://res.cloudinary.com/sensus/image/upload/v1/posts/sample.jpg")));
            MediaStorage.DeleteImageAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(true);
            services.RemoveAll<IMediaStorage>();
            services.AddSingleton(MediaStorage);

            services.RemoveAll<IOfferFavoriteRepository>();
            services.AddSingleton(OfferFavoriteRepository);

            CacheService.IsAvailable.Returns(true);
            CacheService.GetAsync<long?>(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((long?)0);
            CacheService.GetAsync<double?>(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((double?)0.0);
            services.RemoveAll<ICacheService>();
            services.AddSingleton(CacheService);

            // Contadores de presupuesto de Sensi IA (Spec 049): disponibles y sin consumo previo
            BudgetCounterStore.IsAvailable.Returns(true);
            BudgetCounterStore.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((double?)0d);
            BudgetCounterStore.IncrementAsync(Arg.Any<string>(), Arg.Any<double>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).Returns((double?)1d);
            services.RemoveAll<IBudgetCounterStore>();
            services.AddSingleton(BudgetCounterStore);

            // Intereses del usuario (Spec 054)
            services.RemoveAll<IUserInterestsRepository>();
            services.AddSingleton(UserInterestsRepository);

            // Registro de interacciones (Spec 055)
            services.RemoveAll<IOfferInteractionRecorder>();
            services.AddSingleton(OfferInteractionRecorder);

            // Feed de promociones (Spec 042)
            UserAffinityReader.GetCategoryAffinitiesAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
                .Returns(new Dictionary<string, double>());
            services.RemoveAll<IUserAffinityReader>();
            services.AddSingleton(UserAffinityReader);

            FeedSnapshotStore.SaveAsync(Arg.Any<Guid>(), Arg.Any<FeedSnapshot>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
                .Returns(true);
            services.RemoveAll<IFeedSnapshotStore>();
            services.AddSingleton(FeedSnapshotStore);

            services.RemoveAll<IFeedMetricsPublisher>();
            services.AddSingleton(FeedMetricsPublisher);
            OfferLikeRepository.CountByOfferIdsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
                .Returns(new Dictionary<Guid, int>());
            OfferLikeRepository.GetLikedOfferIdsAsync(Arg.Any<Guid>(), Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
                .Returns([]);
            OfferLikeRepository.GetByUserIdsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
                .Returns([]);
            services.RemoveAll<IOfferLikeRepository>();
            services.AddSingleton(OfferLikeRepository);

            StoreReviewRepository.GetByMerchantIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
                .Returns([]);
            StoreReviewRepository.GetRatingSummaryAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
                .Returns(new StoreReviewRatingStats(0.0, 0, new Dictionary<int, int>()));
            StoreReviewRepository.GetPagedByMerchantIdAsync(Arg.Any<Guid>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
                .Returns((new List<StoreReview>(), 0L));
            StoreReviewRepository.GetRatingSummariesByMerchantIdsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
                .Returns(new Dictionary<Guid, (double AverageRating, int ReviewCount)>());
            StoreReviewRepository.GetRecentActivityByUserIdsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
                .Returns([]);
            services.RemoveAll<IStoreReviewRepository>();
            services.AddSingleton(StoreReviewRepository);

            FriendRequestRepository.GetForUserAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
                .Returns([]);
            services.RemoveAll<IFriendRequestRepository>();
            services.AddSingleton(FriendRequestRepository);

            CommunityActivityReader.ReadAsync(
                    Arg.Any<IReadOnlyCollection<Guid>>(),
                    Arg.Any<int>(),
                    Arg.Any<int>(),
                    Arg.Any<CancellationToken>())
                .Returns(call => new PagedResult<CommunityActivityItemDto>(
                    [],
                    0,
                    call.ArgAt<int>(1),
                    call.ArgAt<int>(2)));
            services.RemoveAll<ICommunityActivityReader>();
            services.AddSingleton(CommunityActivityReader);

            services.RemoveAll<ISharedOfferRepository>();
            services.AddSingleton(SharedOfferRepository);

            services.RemoveAll<IFeedPostRepository>();
            services.AddSingleton(FeedPostRepository);

            FeedCommentRepository.GetByPostIdPagedAsync(Arg.Any<Guid>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
                .Returns([]);
            services.RemoveAll<IFeedCommentRepository>();
            services.AddSingleton(FeedCommentRepository);

            services.RemoveAll<IFeedPostVisibilityLookup>();
            services.AddSingleton(FeedPostVisibilityLookup);

            // Me gusta en publicaciones (Spec 039)
            services.RemoveAll<IFeedPostLikeRepository>();
            services.AddSingleton(FeedPostLikeRepository);

            services.RemoveAll<IContentReportRepository>();
            services.AddSingleton(ContentReportRepository);

            services.RemoveAll<IReportTargetService>();
            services.AddSingleton(ReportTargetService);

            services.RemoveAll<IOfferStatusHistoryRepository>();
            services.AddSingleton(OfferStatusHistoryRepository);

            // Auditoría de moderación (Spec 021): sin MongoDB real en los tests de endpoints.
            ModerationAuditRepository
                .ListAsync(
                    Arg.Any<Guid?>(),
                    Arg.Any<ModerationTargetType?>(),
                    Arg.Any<ModerationVerdict?>(),
                    Arg.Any<DateTime?>(),
                    Arg.Any<DateTime?>(),
                    Arg.Any<int>(),
                    Arg.Any<int>(),
                    Arg.Any<CancellationToken>())
                .Returns(Task.FromResult<(IReadOnlyList<ModerationAuditRecord> Items, long TotalCount)>(([], 0L)));
            services.RemoveAll<IModerationAuditRepository>();
            services.AddSingleton(ModerationAuditRepository);

            // Entrega de contenido (Spec 023): clave HMAC determinista por fábrica y sin red externa.
            services.Configure<MediaDeliverySettings>(settings =>
            {
                settings.SigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                settings.PublicBaseUrl = "https://localhost";
                settings.PublicTtlMinutes = 60;
                settings.PrivateTtlMinutes = 5;
                settings.PublicCacheSeconds = 86400;
            });

            MediaContentProxy.OpenReadAsync(Arg.Any<MediaAsset>(), Arg.Any<CancellationToken>())
                .Returns(Result.Failure<MediaContentPayload>(
                    Error.Unavailable("MediaDelivery.ContentUnavailable", "El contenido multimedia no está disponible.")));
            services.RemoveAll<IMediaContentProxy>();
            services.AddSingleton(MediaContentProxy);

            CdnCacheInvalidator.InvalidateAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(true);
            services.RemoveAll<ICdnCacheInvalidator>();
            services.AddSingleton(CdnCacheInvalidator);

            SavedOfferRepository.GetSavedOfferIdsByUserAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
                .Returns([]);
            SavedOfferRepository.GetUserIdsByOfferAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
                .Returns([]);
            services.RemoveAll<ISavedOfferRepository>();
            services.AddSingleton(SavedOfferRepository);

            AccountDataEraser.EraseAsync(Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>())
                .Returns(new AccountErasureSummary(0, 0));
            services.RemoveAll<IAccountDataEraser>();
            services.AddSingleton(AccountDataEraser);
        });
    }
}
