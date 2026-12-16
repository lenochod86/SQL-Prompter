using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;

namespace SqlPrompter.Core.Settings
{
    /// <summary>Which databases and schemas load suggestions (#590).</summary>
    public enum MetadataLoadMode
    {
        /// <summary>Every database and schema (the rules are kept but not used).</summary>
        All,

        /// <summary>Only what a rule matches.</summary>
        OnlyThese,

        /// <summary>Everything except what a rule matches.</summary>
        AllExceptThese,
    }

    /// <summary>A server, database and schema, each with the wildcards * and ?; an empty part matches everything.</summary>
    [DataContract]
    public sealed class MetadataLoadRule
    {
        [DataMember(Name = "server")]
        public string Server { get; set; }

        [DataMember(Name = "database")]
        public string Database { get; set; }

        /// <summary>Empty: the whole database.</summary>
        [DataMember(Name = "schema")]
        public string Schema { get; set; }

        public MetadataLoadRule Clone() => new MetadataLoadRule { Server = Server, Database = Database, Schema = Schema };
    }

    /// <summary>The settings page Connections: what metadata SQL Prompter loads.</summary>
    [DataContract]
    public sealed class MetadataLoadSettings
    {
        public MetadataLoadSettings()
        {
            SetDefaults();
        }

        public MetadataLoadMode Mode { get; set; }

        /// <summary>The JSON serializer writes enums as numbers; the file holds the readable name instead.</summary>
        [DataMember(Name = "mode")]
        private string ModeText
        {
            get => Mode.ToString();
            set => Mode = System.Enum.TryParse(value, true, out MetadataLoadMode parsed) ? parsed : MetadataLoadMode.All;
        }

        [DataMember(Name = "rules")]
        public List<MetadataLoadRule> Rules { get; set; }

        /// <summary>Load the names, databases, objects and columns of linked servers (four-part names).</summary>
        [DataMember(Name = "loadLinkedServers")]
        public bool LoadLinkedServers { get; set; }

        public MetadataLoadSettings Clone() => new MetadataLoadSettings
        {
            Mode = Mode,
            Rules = (Rules ?? new List<MetadataLoadRule>()).Where(r => r != null).Select(r => r.Clone()).ToList(),
            LoadLinkedServers = LoadLinkedServers,
        };

        /// <summary>A text that changes whenever something that decides what loads changes (the caches are dropped then).</summary>
        public string Fingerprint() =>
            Mode + "|" + LoadLinkedServers + "|" + string.Join("|", (Rules ?? new List<MetadataLoadRule>()).Where(r => r != null).Select(r => r.Server + "/" + r.Database + "/" + r.Schema));

        [OnDeserializing]
        private void OnDeserializing(StreamingContext context) => SetDefaults();

        [OnDeserialized]
        private void OnDeserialized(StreamingContext context) => Rules = (Rules ?? new List<MetadataLoadRule>()).Where(r => r != null).ToList();

        private void SetDefaults()
        {
            Mode = MetadataLoadMode.All;
            Rules = new List<MetadataLoadRule>();
            LoadLinkedServers = true;
        }
    }
}
