using Nodsoft.MoltenObsidian.Tool.Tests;
using TUnit.Core.Interfaces;

// Each end-to-end case launches a .NET process, and both target frameworks can run together.
[assembly: ParallelLimiter<CliProcessLimit>]

namespace Nodsoft.MoltenObsidian.Tool.Tests;

internal sealed class CliProcessLimit : IParallelLimit
{
	public int Limit => 4;
}
