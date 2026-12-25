using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace ClientStudent
{
    public class JsonGet
    {
        [JsonPropertyName("module")]
        public string Module { get; set; } = "";

        [JsonPropertyName("action")]
        public string Action { get; set; } = "";

        [JsonPropertyName("data")]
        public string Data { get; set; } = "";

        [JsonPropertyName("time")]
        public string Time { get; set; } = "";

    }
}
