using AwesomeAssertions;
using Microsoft.AspNetCore.Mvc;
using Moq;
using PromoCodeFactory.Core.Abstractions.Repositories;
using PromoCodeFactory.Core.Domain.Administration;
using PromoCodeFactory.Core.Domain.PromoCodeManagement;
using PromoCodeFactory.Core.Exceptions;
using PromoCodeFactory.WebHost.Controllers;
using PromoCodeFactory.WebHost.Models.Partners;
using Soenneker.Utils.AutoBogus;

namespace PromoCodeFactory.UnitTests.WebHost.Controllers.Partners;

public class SetLimitTests
{
    private readonly Mock<IRepository<Partner>> _partnersRepositoryMock;
    private readonly Mock<IRepository<PartnerPromoCodeLimit>> _partnerLimitsRepositoryMock;
    private readonly PartnersController _sut;

    public SetLimitTests()
    {
        _partnersRepositoryMock = new Mock<IRepository<Partner>>();
        _partnerLimitsRepositoryMock = new Mock<IRepository<PartnerPromoCodeLimit>>();
        _sut = new PartnersController(_partnersRepositoryMock.Object, _partnerLimitsRepositoryMock.Object);
    }

    [Fact]
    public async Task CreateLimit_WhenPartnerNotFound_ReturnsNotFound()
    {
        var partnerId = Guid.NewGuid();
        var request = CreateRequest();
        _partnersRepositoryMock
            .Setup(r => r.GetById(partnerId, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Partner?)null);

        var result = await _sut.CreateLimit(partnerId, request, CancellationToken.None);

        result.Result.Should().BeOfType<NotFoundObjectResult>();
        var notFoundResult = (NotFoundObjectResult)result.Result!;
        notFoundResult.Value.Should().BeOfType<ProblemDetails>();
        var problemDetails = (ProblemDetails)notFoundResult.Value!;
        problemDetails.Title.Should().Be("Partner not found");
        problemDetails.Detail.Should().Contain(partnerId.ToString());
        _partnerLimitsRepositoryMock.Verify(
            r => r.Add(It.IsAny<PartnerPromoCodeLimit>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task CreateLimit_WhenPartnerBlocked_ReturnsUnprocessableEntity()
    {
        var partnerId = Guid.NewGuid();
        var request = CreateRequest();
        var partner = CreatePartner(partnerId, isActive: false);

        _partnersRepositoryMock
            .Setup(r => r.GetById(partnerId, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(partner);

        var result = await _sut.CreateLimit(partnerId, request, CancellationToken.None);

        result.Result.Should().BeOfType<UnprocessableEntityObjectResult>();
        var objectResult = (UnprocessableEntityObjectResult)result.Result!;
        objectResult.Value.Should().BeOfType<ProblemDetails>();
        var problemDetails = (ProblemDetails)objectResult.Value!;
        problemDetails.Title.Should().Be("Partner blocked");
        problemDetails.Detail.Should().Be("Cannot create limit for a blocked partner.");
        _partnerLimitsRepositoryMock.Verify(
            r => r.Add(It.IsAny<PartnerPromoCodeLimit>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task CreateLimit_WhenValidRequest_ReturnsCreatedAndAddsLimit()
    {
        var partnerId = Guid.NewGuid();
        var request = CreateRequest();
        var partner = CreatePartner(partnerId, isActive: true);

        _partnersRepositoryMock
            .Setup(r => r.GetById(partnerId, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(partner);

        PartnerPromoCodeLimit? addedLimit = null;
        _partnerLimitsRepositoryMock
            .Setup(r => r.Add(It.IsAny<PartnerPromoCodeLimit>(), It.IsAny<CancellationToken>()))
            .Callback<PartnerPromoCodeLimit, CancellationToken>((limit, _) => addedLimit = limit)
            .Returns(Task.CompletedTask);

        var result = await _sut.CreateLimit(partnerId, request, CancellationToken.None);

        result.Result.Should().BeOfType<CreatedAtActionResult>();
        var createdResult = (CreatedAtActionResult)result.Result!;
        createdResult.ActionName.Should().Be(nameof(PartnersController.GetLimit));
        createdResult.RouteValues!["partnerId"].Should().Be(partnerId);
        createdResult.RouteValues["limitId"].Should().Be(addedLimit!.Id);

        var response = createdResult.Value.Should().BeOfType<PartnerPromoCodeLimitResponse>().Subject;
        response.Id.Should().Be(addedLimit.Id);
        response.Limit.Should().Be(request.Limit);
        response.EndAt.Should().Be(request.EndAt);
        response.IssuedCount.Should().Be(0);
        response.CanceledAt.Should().BeNull();

        addedLimit.Partner.Should().BeSameAs(partner);
        _partnerLimitsRepositoryMock.Verify(
            r => r.Add(It.IsAny<PartnerPromoCodeLimit>(), It.IsAny<CancellationToken>()),
            Times.Once);
        _partnersRepositoryMock.Verify(
            r => r.Update(It.IsAny<Partner>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task CreateLimit_WhenValidRequestWithActiveLimits_CancelsOldLimitsAndAddsNew()
    {
        var partnerId = Guid.NewGuid();
        var request = CreateRequest();
        var partner = CreatePartner(partnerId, isActive: true);
        var firstActiveLimit = CreateLimit(partner, canceledAt: null);
        var secondActiveLimit = CreateLimit(partner, canceledAt: null);
        var alreadyCanceledLimit = CreateLimit(partner, canceledAt: DateTimeOffset.UtcNow.AddDays(-5));
        var canceledAtBefore = alreadyCanceledLimit.CanceledAt;

        _partnersRepositoryMock
            .Setup(r => r.GetById(partnerId, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(partner);

        _partnersRepositoryMock
            .Setup(r => r.Update(It.IsAny<Partner>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        PartnerPromoCodeLimit? addedLimit = null;
        _partnerLimitsRepositoryMock
            .Setup(r => r.Add(It.IsAny<PartnerPromoCodeLimit>(), It.IsAny<CancellationToken>()))
            .Callback<PartnerPromoCodeLimit, CancellationToken>((limit, _) => addedLimit = limit)
            .Returns(Task.CompletedTask);

        var result = await _sut.CreateLimit(partnerId, request, CancellationToken.None);

        result.Result.Should().BeOfType<CreatedAtActionResult>();
        firstActiveLimit.CanceledAt.Should().NotBeNull();
        secondActiveLimit.CanceledAt.Should().NotBeNull();
        alreadyCanceledLimit.CanceledAt.Should().Be(canceledAtBefore);
        addedLimit.Should().NotBeNull();
        addedLimit!.CanceledAt.Should().BeNull();
        addedLimit.Limit.Should().Be(request.Limit);
        _partnersRepositoryMock.Verify(
            r => r.Update(partner, It.IsAny<CancellationToken>()),
            Times.Once);
        _partnerLimitsRepositoryMock.Verify(
            r => r.Add(It.IsAny<PartnerPromoCodeLimit>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task CreateLimit_WhenUpdateThrowsEntityNotFoundException_ReturnsNotFound()
    {
        var partnerId = Guid.NewGuid();
        var request = CreateRequest();
        var partner = CreatePartner(partnerId, isActive: true);
        CreateLimit(partner, canceledAt: null);

        _partnersRepositoryMock
            .Setup(r => r.GetById(partnerId, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(partner);

        _partnersRepositoryMock
            .Setup(r => r.Update(It.IsAny<Partner>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new EntityNotFoundException<Partner>(partnerId));

        var result = await _sut.CreateLimit(partnerId, request, CancellationToken.None);

        result.Result.Should().BeOfType<NotFoundResult>();
        _partnerLimitsRepositoryMock.Verify(
            r => r.Add(It.IsAny<PartnerPromoCodeLimit>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    private static PartnerPromoCodeLimitCreateRequest CreateRequest()
    {
        return new AutoFaker<PartnerPromoCodeLimitCreateRequest>()
            .RuleFor(r => r.EndAt, f => DateTimeOffset.UtcNow.AddDays(f.Random.Int(1, 365)))
            .RuleFor(r => r.Limit, f => f.Random.Int(1, 100))
            .Generate();
    }

    private static Partner CreatePartner(Guid partnerId, bool isActive)
    {
        var role = new AutoFaker<Role>()
            .RuleFor(r => r.Id, _ => Guid.NewGuid())
            .Generate();

        var employee = new AutoFaker<Employee>()
            .RuleFor(e => e.Id, _ => Guid.NewGuid())
            .RuleFor(e => e.Role, role)
            .Generate();

        return new AutoFaker<Partner>()
            .RuleFor(p => p.Id, _ => partnerId)
            .RuleFor(p => p.IsActive, _ => isActive)
            .RuleFor(p => p.Manager, employee)
            .RuleFor(p => p.PartnerLimits, _ => new List<PartnerPromoCodeLimit>())
            .Generate();
    }

    private static PartnerPromoCodeLimit CreateLimit(Partner partner, DateTimeOffset? canceledAt)
    {
        var limit = new AutoFaker<PartnerPromoCodeLimit>()
            .RuleFor(l => l.Id, _ => Guid.NewGuid())
            .RuleFor(l => l.Partner, partner)
            .RuleFor(l => l.CanceledAt, _ => canceledAt)
            .RuleFor(l => l.CreatedAt, _ => DateTimeOffset.UtcNow.AddDays(-1))
            .RuleFor(l => l.EndAt, _ => DateTimeOffset.UtcNow.AddDays(30))
            .RuleFor(l => l.Limit, f => f.Random.Int(1, 100))
            .RuleFor(l => l.IssuedCount, _ => 0)
            .Generate();

        partner.PartnerLimits.Add(limit);
        return limit;
    }
}