using FluentAssertions;
using MediatR;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Sensus.Application.Users.Commands.EraseAccountData;
using Sensus.Application.Users.Commands.PurgeDeletedAccounts;
using Sensus.Domain.Common;
using Sensus.Domain.Repositories;

namespace Sensus.Application.UnitTests.Users.Commands;

/// <summary>Purga de recuperación de cuentas bloqueadas (Spec 064, FR-064-05; FR-060-06).</summary>
public class PurgeDeletedAccountsCommandHandlerTests
{
    private readonly IUserRepository _userRepository = Substitute.For<IUserRepository>();
    private readonly ISender _sender = Substitute.For<ISender>();
    private readonly PurgeDeletedAccountsCommandHandler _handler;
    private readonly DateTime _cutoff = new(2026, 10, 24, 12, 0, 0, DateTimeKind.Utc);

    public PurgeDeletedAccountsCommandHandlerTests()
    {
        _handler = new PurgeDeletedAccountsCommandHandler(_userRepository, _sender);
    }

    [Fact]
    public async Task Handle_ShouldRunFullCascade_ForEachLockedAccountBeforeCutoff()
    {
        Guid locked = Guid.NewGuid();
        _userRepository.GetIdsDeletedBeforeAsync(_cutoff, PurgeDeletedAccountsCommandHandler.BatchSize, Arg.Any<CancellationToken>())
            .Returns(new[] { locked });
        _sender.Send(Arg.Any<EraseAccountDataCommand>(), Arg.Any<CancellationToken>()).Returns(Result.Success());

        Result<PurgeDeletedAccountsResult> result =
            await _handler.Handle(new PurgeDeletedAccountsCommand(_cutoff), CancellationToken.None);

        result.Value.PurgedCount.Should().Be(1);
        await _sender.Received(1).Send(
            Arg.Is<EraseAccountDataCommand>(c => c.UserId == locked), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_ShouldNotPurgeAnything_WhenThereAreNoLockedAccounts()
    {
        _userRepository.GetIdsDeletedBeforeAsync(Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<Guid>());

        Result<PurgeDeletedAccountsResult> result =
            await _handler.Handle(new PurgeDeletedAccountsCommand(_cutoff), CancellationToken.None);

        result.Value.PurgedCount.Should().Be(0);
        await _sender.DidNotReceiveWithAnyArgs().Send(Arg.Any<EraseAccountDataCommand>(), default);
    }

    [Fact]
    public async Task Handle_ShouldContinueWithTheBatch_WhenOneAccountFails()
    {
        Guid broken = Guid.NewGuid();
        Guid healthy = Guid.NewGuid();
        _userRepository.GetIdsDeletedBeforeAsync(Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new[] { broken, healthy });
        _sender.Send(Arg.Is<EraseAccountDataCommand>(c => c.UserId == broken), Arg.Any<CancellationToken>())
            .Throws(new InvalidOperationException("fallo"));
        _sender.Send(Arg.Is<EraseAccountDataCommand>(c => c.UserId == healthy), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        Result<PurgeDeletedAccountsResult> result =
            await _handler.Handle(new PurgeDeletedAccountsCommand(_cutoff), CancellationToken.None);

        result.Value.PurgedCount.Should().Be(1);
    }
}
