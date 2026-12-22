#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;

namespace BotKit
{
    /// <summary>
    /// 场景创建参数（命令行 --key value 以及内置选项的统一只读视图）。
    /// 插件场景通过它读取自己的配置，例如 gate 地址、命令号、业务负载等。
    /// </summary>
    public sealed class ScenarioArgs
    {
        private readonly Dictionary<string, string> _values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public ScenarioArgs()
        {
        }

        public ScenarioArgs(IEnumerable<KeyValuePair<string, string>> values)
        {
            if (values == null) return;
            foreach (var pair in values)
            {
                if (!string.IsNullOrEmpty(pair.Key)) _values[pair.Key] = pair.Value ?? string.Empty;
            }
        }

        public IReadOnlyDictionary<string, string> Values => _values;

        public bool Has(string key)
        {
            return _values.ContainsKey(key);
        }

        public string Get(string key, string defaultValue = "")
        {
            return _values.TryGetValue(key, out var value) ? value : defaultValue;
        }

        public int GetInt(string key, int defaultValue)
        {
            if (!_values.TryGetValue(key, out var text) || string.IsNullOrWhiteSpace(text)) return defaultValue;
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : defaultValue;
        }

        public long GetLong(string key, long defaultValue)
        {
            if (!_values.TryGetValue(key, out var text) || string.IsNullOrWhiteSpace(text)) return defaultValue;
            return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : defaultValue;
        }

        public double GetDouble(string key, double defaultValue)
        {
            if (!_values.TryGetValue(key, out var text) || string.IsNullOrWhiteSpace(text)) return defaultValue;
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : defaultValue;
        }

        public bool GetBool(string key, bool defaultValue)
        {
            if (!_values.TryGetValue(key, out var text) || string.IsNullOrWhiteSpace(text)) return defaultValue;
            text = text.Trim();
            if (string.Equals(text, "1", StringComparison.Ordinal) || string.Equals(text, "true", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(text, "0", StringComparison.Ordinal) || string.Equals(text, "false", StringComparison.OrdinalIgnoreCase)) return false;
            return defaultValue;
        }

        public void Set(string key, string value)
        {
            _values[key] = value ?? string.Empty;
        }
    }
}
