using SPTarkov.Server.Core.Models.Spt.Mod;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SimpleGameDataModification
{
    public record ModMetadata : AbstractModMetadata
    {
        public override string ModGuid { get; init; } = "com.deng.simplegamedatamodification";
        public override string Name { get; init; } = "Simple Game Data Modification";
        public override string Author { get; init; } = "等雨停";
        public override List<string>? Contributors { get; init; }
        public override SemanticVersioning.Version Version { get; init; } = new("1.7.0-alpha");
        public override SemanticVersioning.Range SptVersion { get; init; } = new("^4.0.0");
        public override List<string>? Incompatibilities { get; init; }
        public override Dictionary<string, SemanticVersioning.Range>? ModDependencies { get; init; }
        public override string? Url { get; init; }
        public override bool? IsBundleMod { get; init; }
        public override string License { get; init; } = "MIT";

    }
}
