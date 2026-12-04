using System.ComponentModel.DataAnnotations;
using System.Reflection;
using HospitalitySaaS.Api.Controllers;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class PlatformAdminBootstrapDtoTests
{
    [Fact]
    public void BootstrapTokenValidationAttributesAreOnRecordConstructorParameter()
    {
        var dtoType = typeof(BootstrapPlatformAdminDto);
        var parameter = Assert.Single(dtoType.GetConstructors().Single().GetParameters(),
            parameter => parameter.Name == nameof(BootstrapPlatformAdminDto.BootstrapToken));

        Assert.NotNull(parameter.GetCustomAttribute<RequiredAttribute>());
        var length = parameter.GetCustomAttribute<StringLengthAttribute>();
        Assert.NotNull(length);
        Assert.Equal(256, length.MaximumLength);
        Assert.Equal(32, length.MinimumLength);
        Assert.Empty(dtoType.GetProperty(nameof(BootstrapPlatformAdminDto.BootstrapToken))!
            .GetCustomAttributes<ValidationAttribute>());
    }
}
