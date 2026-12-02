using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using Sensus.Application.Common.Interfaces;
using Sensus.Infrastructure.Persistence.Mongo;
using Sensus.Infrastructure.Persistence.Mongo.Documents;
using Sensus.Infrastructure.Persistence.Mongo.Repositories;
using Testcontainers.MongoDb;
using Xunit;

namespace Sensus.IntegrationTests.Persistence;

/// <summary>
/// Spec 064 (FR-064-02 a FR-064-04, NFR-064-02): borrado físico en cascada contra MongoDB real (Testcontainers).
/// </summary>
public sealed class MongoAccountDataEraserTests : IAsyncLifetime
{
    private readonly string? _envConn = Environment.GetEnvironmentVariable("MONGO_CONNECTION_STRING");
    private readonly string _databaseName = $"sensus_erasure_{Guid.NewGuid():N}";
    private MongoDbContainer? _container;
    private string _connectionString = string.Empty;
    private MongoDbContext _context = null!;
    private MongoAccountDataEraser _eraser = null!;

    public async Task InitializeAsync()
    {
        if (!string.IsNullOrWhiteSpace(_envConn))
        {
            _connectionString = _envConn;
        }
        else
        {
            _container = new MongoDbBuilder("mongo:7.0").Build();
            await _container.StartAsync();
            _connectionString = _container.GetConnectionString();
        }

        _context = new MongoDbContext(
            Options.Create(new MongoDbSettings { ConnectionString = _connectionString, DatabaseName = _databaseName }),
            NullLogger<MongoDbContext>.Instance);
        _eraser = new MongoAccountDataEraser(_context);
    }

    public async Task DisposeAsync()
    {
        if (!string.IsNullOrWhiteSpace(_envConn))
        {
            await new MongoClient(_connectionString).DropDatabaseAsync(_databaseName);
        }
        else if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    [Fact]
    public async Task EraseAsync_ShouldDeleteOwnedDataAndUnlinkSharedRecords_WithoutTouchingOtherUsers()
    {
        Guid userId = Guid.NewGuid();
        Guid otherId = Guid.NewGuid();
        Guid merchantId = Guid.NewGuid();
        await SeedAsync(userId, otherId, merchantId);

        AccountErasureSummary summary = await _eraser.EraseAsync(userId, merchantId, CancellationToken.None);

        summary.DeletedDocuments.Should().BeGreaterThan(0);
        (await Count(_context.Devices, d => d.UserId == userId)).Should().Be(0);
        (await Count(_context.NotificationSettings, d => d.UserId == userId)).Should().Be(0);
        (await Count(_context.RefreshTokens, d => d.UserId == userId)).Should().Be(0);
        (await Count(_context.PasswordResetTokens, d => d.UserId == userId)).Should().Be(0);
        (await Count(_context.OfferLikes, d => d.UserId == userId)).Should().Be(0);
        (await Count(_context.OfferFavorites, d => d.UserId == userId)).Should().Be(0);
        (await Count(_context.SavedOffers, d => d.UserId == userId)).Should().Be(0);
        (await Count(_context.FeedPostLikes, d => d.UserId == userId)).Should().Be(0);
        (await Count(_context.OfferViews, d => d.UserId == userId)).Should().Be(0);
        (await Count(_context.Sanctions, d => d.UserId == userId)).Should().Be(0);
        (await Count(_context.SharedOffers, d => d.SenderUserId == userId || d.RecipientUserId == userId)).Should().Be(0);
        (await Count(_context.StoreReviews, d => d.AuthorUserId == userId || d.MerchantId == merchantId)).Should().Be(0);
        (await Count(_context.ContentReports, d => d.ReporterUserId == userId)).Should().Be(0);
        (await Count(_context.OfferClaims, d => d.UserId == userId)).Should().Be(0);
        (await Count(_context.MediaAssets, d => d.OwnerId == userId)).Should().Be(0);

        StoreReviewDocument otherReview = await _context.StoreReviews.Find(r => r.AuthorUserId == otherId).SingleAsync();
        otherReview.LikedByUserIds.Should().NotContain(userId).And.Contain(otherId);
        otherReview.Replies.Should().OnlyContain(reply => reply.AuthorUserId == otherId);

        (await Count(_context.ContentReports, d => d.ReporterUserId == Guid.Empty)).Should().Be(1);
        (await Count(_context.OfferClaims, d => d.UserId == Guid.Empty)).Should().Be(1);
        (await Count(_context.Devices, d => d.UserId == otherId)).Should().Be(1);
        (await Count(_context.OfferFavorites, d => d.UserId == otherId)).Should().Be(1);
    }

    [Fact]
    public async Task EraseAsync_ShouldBeIdempotent()
    {
        Guid userId = Guid.NewGuid();
        await SeedAsync(userId, Guid.NewGuid(), Guid.NewGuid());

        await _eraser.EraseAsync(userId, null, CancellationToken.None);
        AccountErasureSummary second = await _eraser.EraseAsync(userId, null, CancellationToken.None);

        second.Should().Be(new AccountErasureSummary(0, 0));
    }

    private static Task<long> Count<T>(IMongoCollection<T> collection, System.Linq.Expressions.Expression<Func<T, bool>> filter) =>
        collection.CountDocumentsAsync(filter);

    private async Task SeedAsync(Guid userId, Guid otherId, Guid merchantId)
    {
        DateTime now = DateTime.UtcNow;
        foreach (Guid owner in new[] { userId, otherId })
        {
            await _context.Devices.InsertOneAsync(new DeviceDocument { Id = Guid.NewGuid(), UserId = owner, DeviceId = $"d-{owner:N}", Token = $"t-{owner:N}" });
            await _context.OfferFavorites.InsertOneAsync(new OfferFavoriteDocument { Id = Guid.NewGuid(), UserId = owner, OfferId = Guid.NewGuid() });
        }

        await _context.NotificationSettings.InsertOneAsync(new NotificationSettingsDocument { Id = Guid.NewGuid(), UserId = userId });
        await _context.RefreshTokens.InsertOneAsync(new RefreshTokenDocument { Id = Guid.NewGuid(), UserId = userId, TokenHash = $"h-{Guid.NewGuid():N}", ExpiresAtUtc = now.AddDays(1) });
        await _context.PasswordResetTokens.InsertOneAsync(new PasswordResetTokenDocument { Id = Guid.NewGuid(), UserId = userId, TokenHash = "x", ExpiresAtUtc = now.AddHours(1) });
        await _context.OfferLikes.InsertOneAsync(new OfferLikeDocument { Id = Guid.NewGuid(), UserId = userId, OfferId = Guid.NewGuid() });
        await _context.SavedOffers.InsertOneAsync(new SavedOfferDocument { Id = Guid.NewGuid(), UserId = userId, OfferId = Guid.NewGuid() });
        await _context.FeedPostLikes.InsertOneAsync(new FeedPostLikeDocument { Id = Guid.NewGuid(), UserId = userId, PostId = Guid.NewGuid() });
        await _context.OfferViews.InsertOneAsync(new OfferViewDocument { Id = Guid.NewGuid(), UserId = userId, OfferId = Guid.NewGuid(), CreatedAtUtc = now });
        await _context.Sanctions.InsertOneAsync(new SanctionDocument { Id = Guid.NewGuid(), UserId = userId });
        await _context.SharedOffers.InsertOneAsync(new SharedOfferDocument { Id = Guid.NewGuid(), SenderUserId = otherId, RecipientUserId = userId, OfferId = Guid.NewGuid() });
        await _context.StoreReviews.InsertManyAsync(
        [
            new StoreReviewDocument { Id = Guid.NewGuid(), MerchantId = Guid.NewGuid(), AuthorUserId = userId, AuthorName = "Ana" },
            new StoreReviewDocument { Id = Guid.NewGuid(), MerchantId = merchantId, AuthorUserId = Guid.NewGuid(), AuthorName = "Cliente" },
            new StoreReviewDocument
            {
                Id = Guid.NewGuid(),
                MerchantId = Guid.NewGuid(),
                AuthorUserId = otherId,
                AuthorName = "Otro",
                LikedByUserIds = [userId, otherId],
                Replies =
                [
                    new StoreReviewReplySubDocument { Id = Guid.NewGuid(), AuthorUserId = userId, AuthorName = "Ana", Comment = "gracias" },
                    new StoreReviewReplySubDocument { Id = Guid.NewGuid(), AuthorUserId = otherId, AuthorName = "Otro", Comment = "ok" }
                ]
            }
        ]);
        await _context.ContentReports.InsertOneAsync(new ContentReportDocument { Id = Guid.NewGuid(), ReporterUserId = userId, TargetId = Guid.NewGuid() });
        await _context.OfferClaims.InsertOneAsync(new OfferClaimDocument { Id = Guid.NewGuid(), UserId = userId, OfferId = Guid.NewGuid(), MerchantId = Guid.NewGuid() });
        await _context.MediaAssets.InsertOneAsync(new MediaAssetDocument { Id = Guid.NewGuid(), OwnerId = userId, PublicId = "p" });
    }
}
