using System;
using System.Collections.Generic;
using UnityEngine;

namespace BIG.Unity
{
    /// <summary>
    /// PlayerPrefs-based <see cref="IUserData"/> implementation with in-memory cache.
    /// Swap it for a different implementation (Steam Cloud, iOS Keychain...) by registering
    /// another IUserData in an assembly module.
    /// </summary>
    [Register]
    public sealed class UserData : IUserData
    {
        private readonly Dictionary<string, object> _cachedData = new Dictionary<string, object>();

        public void Set<T>(UserDataKey key, T value)
        {
            _cachedData[key] = value;
            PlayerPrefs.SetString(key, value.SerializeJson());
            PlayerPrefs.Save();
        }

        public void Set(UserDataKey key, string value)
        {
            _cachedData[key] = value;
            PlayerPrefs.SetString(key, value);
            PlayerPrefs.Save();
        }

        public void Set(UserDataKey key, int value)
        {
            _cachedData[key] = value;
            PlayerPrefs.SetInt(key, value);
            PlayerPrefs.Save();
        }

        public void Set(UserDataKey key, bool value)
        {
            _cachedData[key] = value;
            PlayerPrefs.SetInt(key, value ? 1 : 0);
            PlayerPrefs.Save();
        }

        public void Set(UserDataKey key, float value)
        {
            _cachedData[key] = value;
            PlayerPrefs.SetFloat(key, value);
            PlayerPrefs.Save();
        }

        public T Get<T>(UserDataKey key) => Get<T>(key, default!);

        public T Get<T>(UserDataKey key, T defaultValue)
        {
            if (_cachedData.TryGetValue(key, out var value))
            {
                return (T)value;
            }

            var data = PlayerPrefs.GetString(key, null);
            if (string.IsNullOrEmpty(data))
            {
                // Key is absent — do NOT cache the default, so a later Get with a different default works.
                return defaultValue;
            }

            var deserializedValue = data.DeserializeJson<T>();
            _cachedData[key] = deserializedValue;
            return deserializedValue;
        }

        public string GetString(UserDataKey key, string defaultValue = "")
        {
            if (_cachedData.TryGetValue(key, out var value))
            {
                return (string)value;
            }

            if (!PlayerPrefs.HasKey(key))
            {
                return defaultValue;
            }

            var data = PlayerPrefs.GetString(key);
            _cachedData[key] = data;
            return data;
        }

        public int GetInt(UserDataKey key, int defaultValue = 0)
        {
            if (_cachedData.TryGetValue(key, out var value))
            {
                return (int)value;
            }

            if (!PlayerPrefs.HasKey(key))
            {
                return defaultValue;
            }

            var data = PlayerPrefs.GetInt(key);
            _cachedData[key] = data;
            return data;
        }

        public bool GetBool(UserDataKey key, bool defaultValue = false)
        {
            if (_cachedData.TryGetValue(key, out var value))
            {
                return (bool)value;
            }

            if (!PlayerPrefs.HasKey(key))
            {
                return defaultValue;
            }

            var boolValue = PlayerPrefs.GetInt(key) != 0;
            _cachedData[key] = boolValue;
            return boolValue;
        }

        public float GetFloat(UserDataKey key, float defaultValue = 0f)
        {
            if (_cachedData.TryGetValue(key, out var value))
            {
                return (float)value;
            }

            if (!PlayerPrefs.HasKey(key))
            {
                return defaultValue;
            }

            var data = PlayerPrefs.GetFloat(key);
            _cachedData[key] = data;
            return data;
        }

        // `struct` is needed with `Enum` to restrict T to actual enum value types.
        public T GetEnum<T>(UserDataKey key, T defaultValue = default(T)) where T : struct, Enum
        {
            if (_cachedData.TryGetValue(key, out var value) && value is string stringValue)
            {
                if (Enum.TryParse(stringValue, out T parsedEnum))
                {
                    return parsedEnum;
                }
            }

            if (!PlayerPrefs.HasKey(key))
            {
                return defaultValue;
            }

            var stringFromPrefs = PlayerPrefs.GetString(key);

            if (Enum.TryParse(stringFromPrefs, out T result) && Enum.IsDefined(typeof(T), result))
            {
                _cachedData[key] = stringFromPrefs;
                return result;
            }

            return defaultValue;
        }
    }
}
