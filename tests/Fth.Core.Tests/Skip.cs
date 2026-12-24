using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Fth.Core;

namespace Fth.Core.Tests;

internal sealed class Skip(string message) : Exception(message);
