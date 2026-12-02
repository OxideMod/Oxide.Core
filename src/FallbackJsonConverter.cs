extern alias References;
using System;
using References::Newtonsoft.Json;

namespace Oxide.Core
{
    internal sealed class FallbackJsonConverter : JsonConverter
    {
        private readonly JsonConverter converter;

        public FallbackJsonConverter(JsonConverter converter)
        {
            this.converter = converter;
        }

        public override bool CanConvert(Type objectType) => converter.CanConvert(Nullable.GetUnderlyingType(objectType) ?? objectType);

        public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer)
        {
            if (value == null)
            {
                writer.WriteNull();
                return;
            }

            Find(serializer, value.GetType()).WriteJson(writer, value, serializer);
        }

        public override object? ReadJson(JsonReader reader, Type objectType, object? existingValue, JsonSerializer serializer)
        {
            Type? underlyingType = Nullable.GetUnderlyingType(objectType);
            if (underlyingType != null && reader.TokenType == JsonToken.Null)
            {
                return null;
            }

            objectType = underlyingType ?? objectType;
            return Find(serializer, objectType).ReadJson(reader, objectType, existingValue, serializer);
        }

        private JsonConverter Find(JsonSerializer serializer, Type type)
        {
            foreach (JsonConverter other in serializer.Converters)
            {
                if (other.CanConvert(type))
                {
                    return other;
                }
            }

            return converter;
        }
    }
}
