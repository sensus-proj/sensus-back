using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using Sensus.Application.Common.Interfaces;
using Sensus.Application.Common.Moderation;
using Sensus.Application.Common.Settings;
using Sensus.Application.Sanctions.Commands.ApplySanction;
using Sensus.Application.Sanctions.Commands.CreateManualSanction;
using Sensus.Application.Sanctions.Commands.RevertSanction;
using Sensus.Application.Sanctions.Common;
using Sensus.Application.Users.Commands.DeleteAccount;
using Sensus.Application.Users.Commands.Logout;
using Sensus.Application.Users.Commands.ResetPassword;
using Sensus.Application.Users.Common;
using Sensus.Domain.Common;
using Sensus.Domain.Entities;
using Sensus.Domain.Enums;
using Sensus.Domain.Repositories;

namespace Sensus.Application.UnitTests.Users;

public class JwtSessionCacheTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void JwtUserValidationSnapshot_FromUser_CapturesTemporaryAndPermanentSuspension()
    {
        var user = User.Create("Ana", "ana@sensus.com", "hash", true, Now).Value;
        var activeSnap = JwtUserValidationSnapshot.FromUser(user);
        activeSnap.IsSuspended(Now).Should().BeFalse();

        user.Suspend(Guid.NewGuid(), Now.AddHours(2), Now);
        var tempSnap = JwtUserValidationSnapshot.FromUser(user);
        tempSnap.PermanentlySuspended.Should().BeFalse();
        tempSnap.IsSuspended(Now.AddHours(1)).Should().BeTrue();
        tempSnap.IsSuspended(Now.AddHours(3)).Should().BeFalse();

        user.Suspend(Guid.NewGuid(), null, Now);
        var permSnap = JwtUserValidationSnapshot.FromUser(user);
        permSnap.PermanentlySuspended.Should().BeTrue();
        permSnap.IsSuspended(Now.AddYears(10)).Should().BeTrue();
    }

    [Fact]
    public async Task LogoutHandler_ShouldInvalidateUserSessionAndRevokeJtiWithRemainingTtl()
    {
        var userRepo = Substitute.For<IUserRepository>();
        var currentUser = Substitute.For<ICurrentUserService>();
        var deviceRepo = Substitute.For<IDeviceRepository>();
        var clock = Substitute.For<IDateTimeProvider>();
        var cache = Substitute.For<ICacheService>();

        var user = User.Create("Luis", "luis@sensus.com", "hash", true, Now).Value;
        currentUser.UserId.Returns(user.Id.ToString());
        currentUser.TokenId.Returns("jti-123");
        currentUser.TokenExpiresAtUtc.Returns(Now.AddMinutes(9));
        clock.UtcNow.Returns(Now);
        userRepo.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);

        var handler = new LogoutCommandHandler(userRepo, currentUser, deviceRepo, null, clock, cache);
        var result = await handler.Handle(new LogoutCommand(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        await cache.Received(1).RemoveAsync(JwtCacheKeys.UserState(user.Id), Arg.Any<CancellationToken>());
        await cache.Received(1).SetAsync(
            JwtCacheKeys.RevokedToken("jti-123"),
            true,
            TimeSpan.FromMinutes(9),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ResetPasswordHandler_ShouldInvalidateUserJwtSessionCache()
    {
        var userRepo = Substitute.For<IUserRepository>();
        var tokenRepo = Substitute.For<IPasswordResetTokenRepository>();
        var hasher = Substitute.For<IPasswordHasher>();
        var clock = Substitute.For<IDateTimeProvider>();
        var cache = Substitute.For<ICacheService>();

        var user = User.Create("Sofía", "sofia@sensus.com", "old-hash", true, Now).Value;
        var rawToken = "reset-token-12345";
        var resetToken = PasswordResetToken.Create(user.Id, user.Correo, rawToken, Now).Value;

        clock.UtcNow.Returns(Now);
        tokenRepo.GetByTokenHashAsync(resetToken.TokenHash, Arg.Any<CancellationToken>()).Returns(resetToken);
        tokenRepo.TryConsumeAsync(resetToken.TokenHash, Now, Arg.Any<CancellationToken>()).Returns(true);
        userRepo.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        hasher.HashPassword(Arg.Any<string>()).Returns("new-hash");

        var handler = new ResetPasswordCommandHandler(userRepo, tokenRepo, hasher, clock, cache);
        var result = await handler.Handle(new ResetPasswordCommand(rawToken, "NewPass123!"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        await cache.Received(1).RemoveAsync(JwtCacheKeys.UserState(user.Id), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DeleteAccountHandler_ShouldInvalidateUserJwtSessionCache()
    {
        var userRepo = Substitute.For<IUserRepository>();
        var comercioRepo = Substitute.For<IComercioRepository>();
        var tokenRepo = Substitute.For<IPasswordResetTokenRepository>();
        var currentUser = Substitute.For<ICurrentUserService>();
        var hasher = Substitute.For<IPasswordHasher>();
        var imageStorage = Substitute.For<IProfileImageStorage>();
        var clock = Substitute.For<IDateTimeProvider>();
        var cdn = Substitute.For<ICdnCacheInvalidator>();
        var sender = Substitute.For<MediatR.ISender>();
        var cache = Substitute.For<ICacheService>();

        var user = User.Create("Elena", "elena@sensus.com", "hash", true, Now).Value;
        currentUser.UserId.Returns(user.Id.ToString());
        clock.UtcNow.Returns(Now);
        userRepo.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        hasher.VerifyPassword("Pass123!", "hash").Returns(true);
        sender.Send(Arg.Any<Sensus.Application.Users.Commands.CloseAccountContent.CloseAccountContentCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(new Sensus.Application.Users.Commands.CloseAccountContent.CloseAccountContentResult(0, 0, 0, 0, 0)));
        userRepo.MarkAsDeletedAsync(user.Id, Arg.Any<DateTime>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(true);

        var handler = new DeleteAccountCommandHandler(userRepo, currentUser, hasher, clock, sender, cache);

        var result = await handler.Handle(new DeleteAccountCommand("Pass123!"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        // Spec 064 (FR-064-06): invalidación antes y después de persistir la baja.
        await cache.Received(2).RemoveAsync(JwtCacheKeys.UserState(user.Id), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SanctionHandlers_ShouldInvalidateUserJwtSessionCache_OnApplyAndRevert()
    {
        var sanctionRepo = Substitute.For<ISanctionRepository>();
        var userRepo = Substitute.For<IUserRepository>();
        var currentUser = Substitute.For<ICurrentUserService>();
        var notifier = Substitute.For<ISanctionNotifier>();
        var metrics = Substitute.For<ISanctionMetrics>();
        var clock = Substitute.For<IDateTimeProvider>();
        var cache = Substitute.For<ICacheService>();

        var adminId = Guid.NewGuid();
        var target = User.Create("Target", "target@sensus.com", "hash", true, Now).Value;
        currentUser.UserId.Returns(adminId.ToString());
        currentUser.Roles.Returns([RoleType.Administrador]);
        clock.UtcNow.Returns(Now);
        userRepo.GetByIdAsync(target.Id, Arg.Any<CancellationToken>()).Returns(target);

        var createHandler = new CreateManualSanctionCommandHandler(
            sanctionRepo,
            userRepo,
            currentUser,
            notifier,
            metrics,
            clock,
            Substitute.For<ILogger<CreateManualSanctionCommandHandler>>(),
            cache);

        var createResult = await createHandler.Handle(new CreateManualSanctionCommand(target.Id, "Spam", 24), CancellationToken.None);
        createResult.IsSuccess.Should().BeTrue();
        await cache.Received(1).RemoveAsync(JwtCacheKeys.UserState(target.Id), Arg.Any<CancellationToken>());

        var sanction = Sanction.CreateManual(target.Id, adminId, "Spam", Now, 24).Value;
        target.Suspend(sanction.Id, sanction.EndsAtUtc, Now);
        sanctionRepo.GetByIdAsync(sanction.Id, Arg.Any<CancellationToken>()).Returns(sanction);
        sanctionRepo.GetActiveByUserAsync(target.Id, Now, Arg.Any<CancellationToken>()).Returns([]);

        var revertHandler = new RevertSanctionCommandHandler(
            sanctionRepo,
            userRepo,
            currentUser,
            notifier,
            metrics,
            clock,
            Substitute.For<ILogger<RevertSanctionCommandHandler>>(),
            cache);

        var revertResult = await revertHandler.Handle(new RevertSanctionCommand(sanction.Id, "Error"), CancellationToken.None);
        revertResult.IsSuccess.Should().BeTrue();
        await cache.Received(2).RemoveAsync(JwtCacheKeys.UserState(target.Id), Arg.Any<CancellationToken>());

        var autoHandler = new ApplySanctionCommandHandler(
            sanctionRepo,
            userRepo,
            notifier,
            metrics,
            clock,
            Options.Create(new SanctionSettings { Enabled = true, TriggerDecision = "Rejected" }),
            Substitute.For<ILogger<ApplySanctionCommandHandler>>(),
            cache);

        var autoResult = await autoHandler.Handle(new ApplySanctionCommand(target.Id, Guid.NewGuid(), "Rejected", ["hate"], null, null), CancellationToken.None);
        autoResult.IsSuccess.Should().BeTrue();
        await cache.Received(3).RemoveAsync(JwtCacheKeys.UserState(target.Id), Arg.Any<CancellationToken>());
    }
}
