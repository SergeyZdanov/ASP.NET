using AwesomeAssertions;
using Microsoft.AspNetCore.Mvc;
using Moq;
using PromoCodeFactory.Core.Abstractions.Repositories;
using PromoCodeFactory.Core.Domain.Administration;
using PromoCodeFactory.Core.Domain.PromoCodeManagement;
using PromoCodeFactory.WebHost.Controllers;
using PromoCodeFactory.WebHost.Models.PromoCodes;
using Soenneker.Utils.AutoBogus;
using System.Linq.Expressions;

namespace PromoCodeFactory.UnitTests.WebHost.Controllers.PromoCodes;

public class CreateTests
{
    private readonly Mock<IRepository<PromoCode>> _promoCodesRepositoryMock;
    private readonly Mock<IRepository<Customer>> _customersRepositoryMock;
    private readonly Mock<IRepository<CustomerPromoCode>> _customerPromoCodesRepositoryMock;
    private readonly Mock<IRepository<Partner>> _partnersRepositoryMock;
    private readonly Mock<IRepository<Preference>> _preferencesRepositoryMock;
    private readonly PromoCodesController _sut;

    public CreateTests()
    {
        _promoCodesRepositoryMock = new Mock<IRepository<PromoCode>>();
        _customersRepositoryMock = new Mock<IRepository<Customer>>();
        _customerPromoCodesRepositoryMock = new Mock<IRepository<CustomerPromoCode>>();
        _partnersRepositoryMock = new Mock<IRepository<Partner>>();
        _preferencesRepositoryMock = new Mock<IRepository<Preference>>();
        _sut = new PromoCodesController(
            _promoCodesRepositoryMock.Object,
            _customersRepositoryMock.Object,
            _customerPromoCodesRepositoryMock.Object,
            _partnersRepositoryMock.Object,
            _preferencesRepositoryMock.Object);
    }

    [Fact]
    public async Task Create_WhenPartnerNotFound_ReturnsNotFound()
    {
        var request = CreateRequest();
        _partnersRepositoryMock
            .Setup(r => r.GetById(request.PartnerId, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Partner?)null);

        var result = await _sut.Create(request, CancellationToken.None);

        result.Result.Should().BeOfType<NotFoundObjectResult>();
        var notFoundResult = (NotFoundObjectResult)result.Result!;
        notFoundResult.Value.Should().BeOfType<ProblemDetails>();
        var problemDetails = (ProblemDetails)notFoundResult.Value!;
        problemDetails.Title.Should().Be("Partner not found");
        problemDetails.Detail.Should().Contain(request.PartnerId.ToString());
        _promoCodesRepositoryMock.Verify(
            r => r.Add(It.IsAny<PromoCode>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Create_WhenPreferenceNotFound_ReturnsNotFound()
    {
        var request = CreateRequest();
        var partner = CreatePartnerWithActiveLimit(request.PartnerId);

        _partnersRepositoryMock
            .Setup(r => r.GetById(request.PartnerId, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(partner);

        _preferencesRepositoryMock
            .Setup(r => r.GetById(request.PreferenceId, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Preference?)null);

        var result = await _sut.Create(request, CancellationToken.None);

        result.Result.Should().BeOfType<NotFoundObjectResult>();
        var notFoundResult = (NotFoundObjectResult)result.Result!;
        notFoundResult.Value.Should().BeOfType<ProblemDetails>();
        var problemDetails = (ProblemDetails)notFoundResult.Value!;
        problemDetails.Title.Should().Be("Preference not found");
        problemDetails.Detail.Should().Contain(request.PreferenceId.ToString());
        _promoCodesRepositoryMock.Verify(
            r => r.Add(It.IsAny<PromoCode>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Create_WhenNoActiveLimit_ReturnsUnprocessableEntity()
    {
        var request = CreateRequest();
        var partner = CreatePartner(request.PartnerId);
        AddLimit(partner, canceledAt: DateTimeOffset.UtcNow.AddDays(-1));
        AddLimit(partner, endAt: DateTimeOffset.UtcNow.AddDays(-1));
        var preference = CreatePreference(request.PreferenceId);

        SetupPartner(partner);
        SetupPreference(preference);
        SetupCustomers();

        var result = await _sut.Create(request, CancellationToken.None);

        result.Result.Should().BeOfType<ObjectResult>();
        var objectResult = (ObjectResult)result.Result!;
        objectResult.StatusCode.Should().Be(422);
        var problemDetails = objectResult.Value.Should().BeOfType<ProblemDetails>().Subject;
        problemDetails.Title.Should().Be("No active limit");
        problemDetails.Detail.Should().Be("Partner has no active promo code limit.");
        _promoCodesRepositoryMock.Verify(
            r => r.Add(It.IsAny<PromoCode>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Create_WhenLimitExceeded_ReturnsUnprocessableEntity()
    {
        var request = CreateRequest();
        var partner = CreatePartner(request.PartnerId);
        var limit = AddLimit(partner, limit: 5, issuedCount: 5);
        var preference = CreatePreference(request.PreferenceId);

        SetupPartner(partner);
        SetupPreference(preference);
        SetupCustomers();

        var result = await _sut.Create(request, CancellationToken.None);

        result.Result.Should().BeOfType<ObjectResult>();
        var objectResult = (ObjectResult)result.Result!;
        objectResult.StatusCode.Should().Be(422);
        var problemDetails = objectResult.Value.Should().BeOfType<ProblemDetails>().Subject;
        problemDetails.Title.Should().Be("Limit exceeded");
        problemDetails.Detail.Should().Contain($"{limit.IssuedCount}/{limit.Limit}");
        limit.IssuedCount.Should().Be(5);
        _promoCodesRepositoryMock.Verify(
            r => r.Add(It.IsAny<PromoCode>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Create_WhenValidRequest_ReturnsCreatedAndIncrementsIssuedCount()
    {
        var request = CreateRequest();
        var partner = CreatePartner(request.PartnerId);
        var limit = AddLimit(partner, limit: 10, issuedCount: 0);
        var preference = CreatePreference(request.PreferenceId);
        var customers = new AutoFaker<Customer>()
            .RuleFor(c => c.Id, _ => Guid.NewGuid())
            .RuleFor(c => c.Preferences, _ => new List<Preference> { preference })
            .RuleFor(c => c.CustomerPromoCodes, _ => new List<CustomerPromoCode>())
            .Generate(2);

        SetupPartner(partner);
        SetupPreference(preference);
        SetupCustomers(customers);

        PromoCode? addedPromoCode = null;
        _promoCodesRepositoryMock
            .Setup(r => r.Add(It.IsAny<PromoCode>(), It.IsAny<CancellationToken>()))
            .Callback<PromoCode, CancellationToken>((promoCode, _) => addedPromoCode = promoCode)
            .Returns(Task.CompletedTask);

        _partnersRepositoryMock
            .Setup(r => r.Update(It.IsAny<Partner>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var result = await _sut.Create(request, CancellationToken.None);

        result.Result.Should().BeOfType<CreatedAtActionResult>();
        var createdResult = (CreatedAtActionResult)result.Result!;
        createdResult.ActionName.Should().Be(nameof(PromoCodesController.GetById));
        createdResult.RouteValues!["id"].Should().Be(addedPromoCode!.Id);

        var response = createdResult.Value.Should().BeOfType<PromoCodeShortResponse>().Subject;
        response.Id.Should().Be(addedPromoCode.Id);
        response.Code.Should().Be(request.Code);
        response.ServiceInfo.Should().Be(request.ServiceInfo);
        response.PartnerId.Should().Be(request.PartnerId);
        response.PreferenceId.Should().Be(request.PreferenceId);
        response.BeginDate.Should().Be(request.BeginDate);
        response.EndDate.Should().Be(request.EndDate);

        addedPromoCode.Partner.Should().BeSameAs(partner);
        addedPromoCode.Preference.Should().BeSameAs(preference);
        addedPromoCode.CustomerPromoCodes.Should().HaveCount(customers.Count);
        addedPromoCode.CustomerPromoCodes
            .Select(cpc => cpc.CustomerId)
            .Should().BeEquivalentTo(customers.Select(c => c.Id));
        addedPromoCode.CustomerPromoCodes
            .Should().OnlyContain(cpc => cpc.PromoCodeId == addedPromoCode.Id && cpc.AppliedAt == null);

        limit.IssuedCount.Should().Be(1);
        _promoCodesRepositoryMock.Verify(
            r => r.Add(It.IsAny<PromoCode>(), It.IsAny<CancellationToken>()),
            Times.Once);
        _partnersRepositoryMock.Verify(
            r => r.Update(partner, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    private static PromoCodeCreateRequest CreateRequest()
    {
        return new AutoFaker<PromoCodeCreateRequest>()
            .RuleFor(r => r.PartnerId, _ => Guid.NewGuid())
            .RuleFor(r => r.PreferenceId, _ => Guid.NewGuid())
            .RuleFor(r => r.BeginDate, f => DateTimeOffset.UtcNow.AddDays(f.Random.Int(1, 10)))
            .RuleFor(r => r.EndDate, f => DateTimeOffset.UtcNow.AddDays(f.Random.Int(20, 60)))
            .Generate();
    }

    private static Partner CreatePartner(Guid partnerId)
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
            .RuleFor(p => p.IsActive, _ => true)
            .RuleFor(p => p.Manager, employee)
            .RuleFor(p => p.PartnerLimits, _ => new List<PartnerPromoCodeLimit>())
            .Generate();
    }

    private static Partner CreatePartnerWithActiveLimit(Guid partnerId)
    {
        var partner = CreatePartner(partnerId);
        AddLimit(partner);
        return partner;
    }

    private static PartnerPromoCodeLimit AddLimit(
        Partner partner,
        int limit = 10,
        int issuedCount = 0,
        DateTimeOffset? canceledAt = null,
        DateTimeOffset? endAt = null)
    {
        var partnerLimit = new AutoFaker<PartnerPromoCodeLimit>()
            .RuleFor(l => l.Id, _ => Guid.NewGuid())
            .RuleFor(l => l.Partner, partner)
            .RuleFor(l => l.CanceledAt, _ => canceledAt)
            .RuleFor(l => l.CreatedAt, _ => DateTimeOffset.UtcNow.AddDays(-1))
            .RuleFor(l => l.EndAt, _ => endAt ?? DateTimeOffset.UtcNow.AddDays(30))
            .RuleFor(l => l.Limit, _ => limit)
            .RuleFor(l => l.IssuedCount, _ => issuedCount)
            .Generate();

        partner.PartnerLimits.Add(partnerLimit);
        return partnerLimit;
    }

    private static Preference CreatePreference(Guid preferenceId)
    {
        return new AutoFaker<Preference>()
            .RuleFor(p => p.Id, _ => preferenceId)
            .RuleFor(p => p.Customers, _ => new List<Customer>())
            .Generate();
    }

    private void SetupPartner(Partner partner)
    {
        _partnersRepositoryMock
            .Setup(r => r.GetById(partner.Id, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(partner);
    }

    private void SetupPreference(Preference preference)
    {
        _preferencesRepositoryMock
            .Setup(r => r.GetById(preference.Id, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(preference);
    }

    private void SetupCustomers(IReadOnlyCollection<Customer>? customers = null)
    {
        _customersRepositoryMock
            .Setup(r => r.GetWhere(
                It.IsAny<Expression<Func<Customer, bool>>>(),
                false,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(customers ?? new List<Customer>());
    }
}