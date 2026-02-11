using System.Security.Claims;
using Npgsql;

namespace puresqls.Endpoints;

internal static class EcommerceGuards
{
    public static async Task<(Guid? UserId, IResult? Error)> EnsureAdminAsync(
        ClaimsPrincipal principal,
        NpgsqlConnection connection)
    {
        var userId = AuthHelpers.TryGetUserId(principal);
        if (userId is null)
        {
            return (null, Results.Unauthorized());
        }

        if (!await AuthHelpers.IsAdminAsync(connection, userId.Value))
        {
            return (null, Results.Forbid());
        }

        return (userId.Value, null);
    }
}
