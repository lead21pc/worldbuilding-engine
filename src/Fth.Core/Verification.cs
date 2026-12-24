using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fth.Core;

public enum Verification
{
    NOT_RUN,
    RUNNING,
    INTERRUPTED,
    PASS,
    FAIL,
    INCONCLUSIVE,
    STALE
}
