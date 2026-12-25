using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace CopilotBuddy.Host
{
	/// <summary>One request travelling over the control channel (named pipe or HTTP body).</summary>
	internal sealed class ControlRequest
	{
		public int Id { get; set; }
		public string Cmd { get; set; } = string.Empty;
		public JsonObject? Args { get; set; }
	}

	/// <summary>One response travelling back to the caller.</summary>
	internal sealed class ControlResponse
	{
		public int Id { get; set; }
		public bool Ok { get; set; }
		public string? Error { get; set; }
		public JsonNode? Data { get; set; }

		public static ControlResponse Success(int id, JsonNode? data) =>
			new ControlResponse { Id = id, Ok = true, Data = data };

		public static ControlResponse Failure(int id, string error) =>
			new ControlResponse { Id = id, Ok = false, Error = error };

		public string ToJson() => JsonSerializer.Serialize(this, Protocol.JsonOptions);
	}

	internal static class Protocol
	{
		public static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
		{
			PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
			DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		};
	}

	/// <summary>Null-safe readers for loosely typed command arguments.</summary>
	internal static class ArgReader
	{
		public static string? GetString(JsonObject? args, string name)
		{
			if (args == null || !args.TryGetPropertyValue(name, out JsonNode? node) || node == null)
				return null;
			try { return node.GetValue<string>(); }
			catch { return node.ToJsonString().Trim('"'); }
		}

		public static double? GetDouble(JsonObject? args, string name)
		{
			if (args == null || !args.TryGetPropertyValue(name, out JsonNode? node) || node == null)
				return null;
			try { return node.GetValue<double>(); }
			catch
			{
				return double.TryParse(node.ToJsonString().Trim('"'), out double parsed) ? parsed : null;
			}
		}

		public static int GetInt(JsonObject? args, string name, int fallback)
		{
			double? value = GetDouble(args, name);
			return value.HasValue ? (int)value.Value : fallback;
		}

		public static JsonObject GetObject(JsonObject? args, string name)
		{
			if (args != null && args.TryGetPropertyValue(name, out JsonNode? node) && node is JsonObject obj)
				return obj;
			return new JsonObject();
		}
	}
}
