using MongoDB.Driver;
using Sensus.Domain.Entities;
using Sensus.Domain.Repositories;
using Sensus.Infrastructure.Persistence.Mongo.Documents;

namespace Sensus.Infrastructure.Persistence.Mongo.Repositories;

/// <summary>
/// Persistencia MongoDB para chinchetas de interés ("Me interesa" / avisos de stock bajo).
/// </summary>
public sealed class MongoSavedOfferRepository(MongoDbContext context) : ISavedOfferRepository
{
    public async Task<bool> ToggleSavedAsync(
        Guid userId,
        Guid offerId,
        DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        var filter = Builders<SavedOfferDocument>.Filter.And(
            Builders<SavedOfferDocument>.Filter.Eq(x => x.UserId, userId),
            Builders<SavedOfferDocument>.Filter.Eq(x => x.OfferId, offerId));

        DeleteResult deleted = await context.SavedOffers.DeleteOneAsync(filter, cancellationToken);
        if (deleted.DeletedCount > 0)
        {
            return false;
        }

        var created = SavedOffer.Create(userId, offerId, nowUtc);
        if (created.IsFailure)
        {
            return false;
        }

        try
        {
            await context.SavedOffers.InsertOneAsync(
                SavedOfferDocument.FromDomain(created.Value),
                cancellationToken: cancellationToken);
            return true;
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            return true;
        }
    }

    public async Task<IReadOnlyList<Guid>> GetSavedOfferIdsByUserAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        return await context.SavedOffers
            .Find(Builders<SavedOfferDocument>.Filter.Eq(x => x.UserId, userId))
            .SortByDescending(x => x.CreatedAtUtc)
            .Project(x => x.OfferId)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Guid>> GetUserIdsByOfferAsync(
        Guid offerId,
        CancellationToken cancellationToken = default)
    {
        return await context.SavedOffers
            .Find(Builders<SavedOfferDocument>.Filter.Eq(x => x.OfferId, offerId))
            .Project(x => x.UserId)
            .ToListAsync(cancellationToken);
    }
}
