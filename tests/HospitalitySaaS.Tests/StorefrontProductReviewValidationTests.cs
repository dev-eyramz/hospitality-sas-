using System.ComponentModel.DataAnnotations;
using HospitalitySaaS.Api.Controllers;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class StorefrontProductReviewValidationTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public void RatingMustBeBetweenOneAndFive(int rating)
    {
        var dto = new SubmitStorefrontProductReviewDto(rating, null);
        var results = new List<ValidationResult>();

        var isValid = Validator.TryValidateObject(
            dto, new ValidationContext(dto), results, validateAllProperties: true);

        Assert.False(isValid);
    }

    [Fact]
    public void CommentCannotExceedTwoThousandCharacters()
    {
        var dto = new SubmitStorefrontProductReviewDto(5, new string('x', 2001));
        var results = new List<ValidationResult>();

        var isValid = Validator.TryValidateObject(
            dto, new ValidationContext(dto), results, validateAllProperties: true);

        Assert.False(isValid);
    }

    [Fact]
    public void ValidRatingAndOptionalCommentAreAccepted()
    {
        var dto = new SubmitStorefrontProductReviewDto(5, "Fresh and delicious.");
        var results = new List<ValidationResult>();

        var isValid = Validator.TryValidateObject(
            dto, new ValidationContext(dto), results, validateAllProperties: true);

        Assert.True(isValid);
    }
}
