namespace ServiceBusViewer.UnitTests.Api.Models;

using System.Text.Json;
using Microsoft.AspNetCore.Http.Json;
using ServiceBusViewer.Api.Converters;
using ServiceBusViewer.Api.Models;
using Xunit;

public sealed class ReceivedMessageStateTests
{
	[Theory]
	[InlineData(ReceivedMessageState.Active, "active")]
	[InlineData(ReceivedMessageState.Deferred, "deferred")]
	[InlineData(ReceivedMessageState.Scheduled, "scheduled")]
	public void ReceivedMessageState_Serialize_BrokerState_WritesLowercaseName(ReceivedMessageState state, string name)
	{
		// Arrange
		var options = new JsonOptions();
		ApiJsonConfiguration.Configure(options);
		string expectedJson = $"\"{name}\"";

		// Act
		string json = JsonSerializer.Serialize(state, options.SerializerOptions);

		// Assert
		Assert.Equal(expectedJson, json);
	}
}
