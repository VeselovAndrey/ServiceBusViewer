namespace ServiceBusViewer.Api.Converters;

using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Json;
using ServiceBusViewer.Api.Endpoints.Viewer.Receive;
using ServiceBusViewer.Api.Endpoints.Viewer.RepublishDeadLetter;
using ServiceBusViewer.Api.Models;

internal static class ApiJsonConfiguration
{
	internal static void Configure(JsonOptions options)
	{
		options.SerializerOptions.Converters.Add(new SubscriptionRuleJsonConverter());
		options.SerializerOptions.Converters.Add(new JsonStringEnumConverter<RepublishMessageIdStrategy>());
		options.SerializerOptions.Converters.Add(new JsonStringEnumConverter<ReceivedMessageState>(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
		options.SerializerOptions.Converters.Add(new JsonStringEnumConverter<ReceiveMode>(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
	}
}
