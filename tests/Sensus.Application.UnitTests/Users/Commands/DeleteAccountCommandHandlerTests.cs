using FluentAssertions;
using MediatR;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Sensus.Application.Common.Interfaces;
using Sensus.Application.Users.Commands.DeleteAccount;
using Sensus.Application.Users.Commands.EraseAccountData;
using Sensus.Application.Users.Common;
using Sensus.Domain.Common;
using Sensus.Domain.Entities;
using Sensus.Domain.Repositories;

namespace Sensus.Application.UnitTests.Users.Commands;

/// <summary>Spec 064: bloqueo previo (FR-064-01) y borrado físico delegado a la cascada (FR-064-02).</summary>
public class DeleteAccountCommandHandlerTests
{
    private readonly IUserRepository _userRepository = Substitute.For<IUserRepository>();
    private readonly ICurrentUserService _currentUserService = Substitute.For<ICurrentUserService>();
    private readonly IPasswordHasher _passwordHasher = Substitute.For<IPasswordHasher>();
    private readonly IDateTimeProvider _dateTimeProvider = Substitute.For<IDateTimeProvider>();
    private readonly ISender _sender = Substitute.For<ISender>();
    private readonly ICacheService _cache = Substitute.For<ICacheService>();
    private readonly DeleteAccountCommandHandler _handler;

    public DeleteAccountCommandHandlerTests()
    {
        _dateTimeProvider.UtcNow.Returns(DateTime.UtcNow);
        _sender.Send(Arg.Any<EraseAccountDataCommand>(), Arg.Any<CancellationToken>()).Returns(Result.Success());
        _handler = new DeleteAccountCommandHandler(
            _userRepository,
            _currentUserService,
            _passwordHasher,
            _dateTimeProvider,
            _sender,
            _cache);
    }

    private User ArrangeAuthenticatedUser(string password)
    {
        var user = User.Create("Target User", "target@sensus.com", "hashed-secret", true, DateTime.UtcNow).Value;
        _currentUserService.UserId.Returns(user.Id.ToString());
        _currentUserService.TokenId.Returns("jti-123");
        _userRepository.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        _userRepository.MarkAsDeletedAsync(user.Id, Arg.Any<DateTime>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(true);
        _passwordHasher.VerifyPassword(password, "hashed-secret").Returns(true);
        return user;
    }

    [Fact]
    public async Task Handle_ShouldLockAccountBeforeErasingData()
    {
        var user = ArrangeAuthenticatedUser("CorrectPassword123#");
        string originalStamp = user.SecurityStamp;

        var result = await _handler.Handle(new DeleteAccountCommand("CorrectPassword123#"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        user.IsDeleted.Should().BeTrue();
        user.SecurityStamp.Should().NotBe(originalStamp);
        Received.InOrder(() =>
        {
            _userRepository.MarkAsDeletedAsync(user.Id, Arg.Any<DateTime>(), user.SecurityStamp, Arg.Any<CancellationToken>());
            _sender.Send(Arg.Is<EraseAccountDataCommand>(c => c.UserId == user.Id), Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task Handle_ShouldInvalidateSessionTwiceAndRevokeCurrentToken()
    {
        var user = ArrangeAuthenticatedUser("CorrectPassword123#");

        await _handler.Handle(new DeleteAccountCommand("CorrectPassword123#"), CancellationToken.None);

        await _cache.Received(2).RemoveAsync(JwtCacheKeys.UserState(user.Id), Arg.Any<CancellationToken>());
        await _cache.Received(1).SetAsync(
            JwtCacheKeys.RevokedToken("jti-123"), true, Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_ShouldStaySuccessfulAndLocked_WhenErasureFails()
    {
        var user = ArrangeAuthenticatedUser("CorrectPassword123#");
        _sender.Send(Arg.Any<EraseAccountDataCommand>(), Arg.Any<CancellationToken>())
            .Throws(new InvalidOperationException("Mongo no disponible"));

        var result = await _handler.Handle(new DeleteAccountCommand("CorrectPassword123#"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        user.IsDeleted.Should().BeTrue();
        await _userRepository.Received(1).MarkAsDeletedAsync(
            user.Id, Arg.Any<DateTime>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_ShouldReturnUnauthorized_WhenPasswordIsIncorrect()
    {
        var user = ArrangeAuthenticatedUser("CorrectPassword123#");

        var result = await _handler.Handle(new DeleteAccountCommand("WrongPassword"), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Auth.InvalidCredentials");
        user.IsDeleted.Should().BeFalse();
        await _userRepository.DidNotReceiveWithAnyArgs().MarkAsDeletedAsync(default, default, default!, default);
        await _sender.DidNotReceiveWithAnyArgs().Send(Arg.Any<EraseAccountDataCommand>(), default);
    }

    [Fact]
    public async Task Handle_ShouldReturnUnauthorized_WhenThereIsNoSession()
    {
        _currentUserService.UserId.Returns((string?)null);

        var result = await _handler.Handle(new DeleteAccountCommand("x"), CancellationToken.None);

        result.Error.Code.Should().Be("Auth.Unauthorized");
    }
}
