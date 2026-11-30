using LocalModelPulse.Abstractions;
using LocalModelPulse.Domain;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace LocalModelPulse.Infrastructure;

public sealed class YamlSourceLoader : ISourceLoader
{
    private readonly IDeserializer _deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();

    public IReadOnlyList<SourceDefinition> Load(string path)
    {
        if (!File.Exists(path)) return [];

        using var reader = File.OpenText(path);
        var config = _deserializer.Deserialize<SourceConfig>(reader);
        return config.Sources
            .Where(s => s.Enabled && !string.IsNullOrWhiteSpace(s.Id) && !string.IsNullOrWhiteSpace(s.Url))
            .ToArray();
    }

    private sealed class SourceConfig
    {
        public List<SourceDefinition> Sources { get; set; } = [];
    }
}
