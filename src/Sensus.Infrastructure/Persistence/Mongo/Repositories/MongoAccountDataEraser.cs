using MongoDB.Driver;
using Sensus.Application.Common.Interfaces;
using Sensus.Infrastructure.Persistence.Mongo.Documents;

namespace Sensus.Infrastructure.Persistence.Mongo.Repositories;

/// <summary>
/// Borrado físico en cascada de los datos de una cuenta en MongoDB (Spec 064, FR-064-02 a FR-064-04).
/// Cada operación filtra por un campo indexado del usuario y es idempotente: repetirla no borra nada más.
/// </summary>
public sealed class MongoAccountDataEraser(MongoDbContext context) : IAccountDataEraser
{
    public async Task<AccountErasureSummary> EraseAsync(
        Guid userId,
        Guid? merchantId,
        CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty)
        {
            return new AccountErasureSummary(0, 0);
        }

        long deleted = 0;
        long unlinked = 0;

        // 1. Datos que pertenecen solo al usuario: borrado físico.
        deleted += await DeleteAsync(context.Devices, Builders<DeviceDocument>.Filter.Eq(d => d.UserId, userId), cancellationToken);
        deleted += await DeleteAsync(context.NotificationSettings, Builders<NotificationSettingsDocument>.Filter.Eq(d => d.UserId, userId), cancellationToken);
        deleted += await DeleteAsync(context.RefreshTokens, Builders<RefreshTokenDocument>.Filter.Eq(t => t.UserId, userId), cancellationToken);
        deleted += await DeleteAsync(context.PasswordResetTokens, Builders<PasswordResetTokenDocument>.Filter.Eq(t => t.UserId, userId), cancellationToken);
        deleted += await DeleteAsync(context.OfferLikes, Builders<OfferLikeDocument>.Filter.Eq(l => l.UserId, userId), cancellationToken);
        deleted += await DeleteAsync(context.OfferFavorites, Builders<OfferFavoriteDocument>.Filter.Eq(f => f.UserId, userId), cancellationToken);
        deleted += await DeleteAsync(context.SavedOffers, Builders<SavedOfferDocument>.Filter.Eq(s => s.UserId, userId), cancellationToken);
        deleted += await DeleteAsync(context.FeedPostLikes, Builders<FeedPostLikeDocument>.Filter.Eq(l => l.UserId, userId), cancellationToken);
        deleted += await DeleteAsync(context.OfferViews, Builders<OfferViewDocument>.Filter.Eq(v => v.UserId, userId), cancellationToken);
        deleted += await DeleteAsync(context.Sanctions, Builders<SanctionDocument>.Filter.Eq(s => s.UserId, userId), cancellationToken);
        deleted += await DeleteAsync(context.SharedOffers, Builders<SharedOfferDocument>.Filter.Eq(s => s.SenderUserId, userId), cancellationToken);
        deleted += await DeleteAsync(context.SharedOffers, Builders<SharedOfferDocument>.Filter.Eq(s => s.RecipientUserId, userId), cancellationToken);
        deleted += await DeleteAsync(context.StoreReviews, Builders<StoreReviewDocument>.Filter.Eq(r => r.AuthorUserId, userId), cancellationToken);
        if (merchantId is { } merchant && merchant != Guid.Empty)
        {
            deleted += await DeleteAsync(context.StoreReviews, Builders<StoreReviewDocument>.Filter.Eq(r => r.MerchantId, merchant), cancellationToken);
        }

        // 2. Registros de otras personas o evidencia: se conserva el registro y se desvincula al usuario.
        UpdateResult reviewLikes = await context.StoreReviews.UpdateManyAsync(
            Builders<StoreReviewDocument>.Filter.AnyEq(r => r.LikedByUserIds, userId),
            Builders<StoreReviewDocument>.Update.Pull(r => r.LikedByUserIds, userId),
            cancellationToken: cancellationToken);
        unlinked += reviewLikes.ModifiedCount;

        UpdateResult reviewReplies = await context.StoreReviews.UpdateManyAsync(
            Builders<StoreReviewDocument>.Filter.ElemMatch(r => r.Replies, reply => reply.AuthorUserId == userId),
            Builders<StoreReviewDocument>.Update.PullFilter(r => r.Replies, reply => reply.AuthorUserId == userId),
            cancellationToken: cancellationToken);
        unlinked += reviewReplies.ModifiedCount;

        unlinked += await UnlinkAsync(
            context.ContentReports,
            Builders<ContentReportDocument>.Filter.Eq(r => r.ReporterUserId, userId),
            Builders<ContentReportDocument>.Update.Set(r => r.ReporterUserId, Guid.Empty),
            cancellationToken);
        unlinked += await UnlinkAsync(
            context.OfferClaims,
            Builders<OfferClaimDocument>.Filter.Eq(c => c.UserId, userId),
            Builders<OfferClaimDocument>.Update.Set(c => c.UserId, Guid.Empty),
            cancellationToken);
        unlinked += await UnlinkAsync(
            context.MediaAssets,
            Builders<MediaAssetDocument>.Filter.Eq(m => m.OwnerId, userId),
            Builders<MediaAssetDocument>.Update.Set(m => m.OwnerId, Guid.Empty),
            cancellationToken);

        return new AccountErasureSummary(deleted, unlinked);
    }

    private static async Task<long> DeleteAsync<TDocument>(
        IMongoCollection<TDocument> collection,
        FilterDefinition<TDocument> filter,
        CancellationToken cancellationToken)
    {
        DeleteResult result = await collection.DeleteManyAsync(filter, cancellationToken);
        return result.DeletedCount;
    }

    private static async Task<long> UnlinkAsync<TDocument>(
        IMongoCollection<TDocument> collection,
        FilterDefinition<TDocument> filter,
        UpdateDefinition<TDocument> update,
        CancellationToken cancellationToken)
    {
        UpdateResult result = await collection.UpdateManyAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount;
    }
}
