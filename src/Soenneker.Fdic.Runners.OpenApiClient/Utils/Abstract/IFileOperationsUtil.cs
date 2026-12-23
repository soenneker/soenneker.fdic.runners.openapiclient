using System.Threading;
using System.Threading.Tasks;

namespace Soenneker.Fdic.Runners.OpenApiClient.Utils.Abstract;

/// <summary>Regenerates the Fdic client from the official reference.</summary>
public interface IFileOperationsUtil
{
    /// <summary>Validates the reference and builds changed contracts before publishing.</summary>
    ValueTask Process(CancellationToken cancellationToken = default);
}
