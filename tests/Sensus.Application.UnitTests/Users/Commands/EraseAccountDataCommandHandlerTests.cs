using FluentAssertions;
using MediatR;
using NSubstitute;
using Sensus.Application.Common.Interfaces;
using Sensus.Application.Users.Commands.CloseAccountContent;
using Sensus.Application.Users.Commands.EraseAccountData;
using Sensus.Application.Users.Common;
using Sensus.Domain.Common;
using Sensus.Domain.Entities;
using Sensus.Domain.Repositories;

namespace Sensus.Application.UnitTests.Users.Commands;

/// <summary>Spec 064: cascada de borrado físico (FR-064-02 a FR-064-04).</summary>
public class EraseAccountDataCommandHandlerTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);

    private readonly IUserRepository _userRepository = Substitute.For<IUserRepository>();
    private readonly IComercioRepository _comercioRepository = Substitute.For<IComercioRepository>();
    private readonly IProfileImageStorage _imageStorage = Substitute.For<IProfileImageStorage>();
    private readonly ICdnCacheInvalidator _cdn = Substitute.For<ICdnCacheInvalidator>();
    private readonly IAccountDataEraser _eraser = Substitute.For<IAccountDataEraser>();
    private readonly ISender _sender = Substitute.For<ISender>();
    private readonly ICacheService _cache = Substitute.For<ICacheService>();
    private readonly IAiConversationRepository _conversations = Substitute.For<IAiConversationRepository>();
    private readonly IAiMessageRepository _messages = Substitute.For<IAiMessageRepository>();
    private readonly IAiTraceLogRepository _traces = Substitute.For<IAiTraceLogRepository>();
    private readonly INotificationLocationRepository _locations = Substitute.For<INotificationLocationRepository>();
    private readonly IUserInterestsRepository _interests = Substitute.For<IUserInterestsRepository>();
    private readonly IOfferInteractionRecorder _interactions = Substitute.For<IOfferInteractionRecorder>();
    private readonly IFriendRequestRepository _friends = Substitute.For<IFriendRequestRepository>();
    private readonly EraseAccountDataCommandHandler _handler;

    public EraseAccountDataCommandHandlerTests()
    {
        _sender.Send(Arg.Any<CloseAccountContentCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(new CloseAccountContentResult(0, 0, 0, 0, 0)));
        _eraser.EraseAsync(Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>())
            .Returns(new AccountErasureSummary(3, 1));
        _handler = new EraseAccountDataCommandHandler(
            _userRepository,
            _comercioRepository,
            _imageStorage,
            _cdn,
            _eraser,
            _sender,
            _cache,
            _conversations,
            _messages,
            _traces,
            _locations,
            _interests,
            _interactions,
            _friends);
    }

    private User ArrangeLockedUser(string? photoUrl = null)
    {
        var user = User.Create("Ana", "ana@sensus.com", "hash", true, Now).Value;
        if (photoUrl is not null)
        {
            user.UpdateProfile("Ana", photoUrl);
        }

        user.MarkAsDeleted(Now);
        _userRepository.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        return user;
    }

    [Fact]
    public async Task Handle_ShouldEraseEveryStoreAndDeleteUserDocumentLast()
    {
        var user = ArrangeLockedUser("https://res.cloudinary.com/demo/image/upload/v1/p.jpg");
        _comercioRepository.GetByUsuarioIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns((Comercio?)null);

        Result result = await _handler.Handle(new EraseAccountDataCommand(user.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        await _imageStorage.Received(1).DeleteImageAsync(user.FotoPerfilUrl!, Arg.Any<CancellationToken>());
        await _comercioRepository.Received(1).DeleteByUsuarioIdAsync(user.Id, Arg.Any<CancellationToken>());
        await _conversations.Received(1).PurgeAllByUserIdAsync(user.Id, Arg.Any<CancellationToken>());
        await _messages.Received(1).PurgeAllByUserIdAsync(user.Id, Arg.Any<CancellationToken>());
        await _traces.Received(1).PurgeAllByUserIdAsync(user.Id, Arg.Any<CancellationToken>());
        await _locations.Received(1).DeleteAsync(user.Id, Arg.Any<CancellationToken>());
        await _interests.Received(1).DeleteByUserIdAsync(user.Id, Arg.Any<CancellationToken>());
        await _interactions.Received(1).PurgeByUserAsync(user.Id, Arg.Any<CancellationToken>());
        await _friends.Received(1).DeleteAllByUserAsync(user.Id, Arg.Any<CancellationToken>());
        await _cache.Received(1).RemoveAsync(JwtCacheKeys.UserState(user.Id), Arg.Any<CancellationToken>());
        Received.InOrder(() =>
        {
            _eraser.EraseAsync(user.Id, null, Arg.Any<CancellationToken>());
            _userRepository.DeleteAsync(user.Id, Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task Handle_ShouldRefuseToEraseAnActiveAccount()
    {
        var user = User.Create("Ana", "ana@sensus.com", "hash", true, Now).Value;
        _userRepository.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);

        Result result = await _handler.Handle(new EraseAccountDataCommand(user.Id), CancellationToken.None);

        result.Error.Code.Should().Be("User.NotLocked");
        await _eraser.DidNotReceiveWithAnyArgs().EraseAsync(default, default, default);
        await _userRepository.DidNotReceiveWithAnyArgs().DeleteAsync(default, default);
    }

    [Fact]
    public async Task Handle_ShouldStillEraseResidue_WhenUserDocumentIsAlreadyGone()
    {
        var userId = Guid.NewGuid();
        _userRepository.GetByIdAsync(userId, Arg.Any<CancellationToken>()).Returns((User?)null);

        Result result = await _handler.Handle(new EraseAccountDataCommand(userId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        await _eraser.Received(1).EraseAsync(userId, null, Arg.Any<CancellationToken>());
        await _imageStorage.DidNotReceiveWithAnyArgs().DeleteImageAsync(default!, default);
    }

    [Fact]
    public async Task Handle_ShouldNotDeleteUser_WhenContentClosureFails()
    {
        var user = ArrangeLockedUser();
        _sender.Send(Arg.Any<CloseAccountContentCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure<CloseAccountContentResult>(Error.Conflict("AccountClosure.Failed", "x")));

        Result result = await _handler.Handle(new EraseAccountDataCommand(user.Id), CancellationToken.None);

        result.Error.Code.Should().Be("AccountClosure.Failed");
        await _userRepository.DidNotReceiveWithAnyArgs().DeleteAsync(default, default);
    }

    [Fact]
    public async Task Handle_ShouldRejectEmptyUserId()
    {
        Result result = await _handler.Handle(new EraseAccountDataCommand(Guid.Empty), CancellationToken.None);

        result.Error.Code.Should().Be("User.InvalidId");
    }
}
