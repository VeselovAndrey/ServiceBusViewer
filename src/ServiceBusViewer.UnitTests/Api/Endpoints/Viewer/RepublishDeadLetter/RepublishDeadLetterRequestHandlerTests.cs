namespace ServiceBusViewer.UnitTests.Api.Endpoints.Viewer.RepublishDeadLetter;

using Microsoft.AspNetCore.Http;
using NSubstitute;
using ServiceBusViewer.Api.Endpoints.Viewer.RepublishDeadLetter;
using ServiceBusViewer.Business.Viewer.Contracts;
using ServiceBusViewer.Business.Viewer.Contracts.ServiceBus;
using ServiceBusViewer.Business.Viewer.Dependencies;
using ServiceBusViewer.UnitTests.TestSupport;
using Xunit;
using ApiRepublishMessageIdStrategy = ServiceBusViewer.Api.Endpoints.Viewer.RepublishDeadLetter.RepublishMessageIdStrategy;
using BusinessRepublishMessageIdStrategy = ServiceBusViewer.Business.Viewer.Contracts.ServiceBus.RepublishMessageIdStrategy;

public sealed class RepublishDeadLetterRequestHandlerTests
{
	[Fact]
	public async Task RepublishDeadLetterRequestHandler_HandleAsync_ValidSequenceNumbers_PassesExactLongValuesToSelectedSetService()
	{
		// Arrange
		long[] expectedSequenceNumbers = [9007199254740993, long.MaxValue];
		RepublishDeadLetterRequest request = new(null, null, ApiRepublishMessageIdStrategy.GuidV7, null, null, ["9007199254740993", "9223372036854775807"]);
		IViewerMessageService service = Substitute.For<IViewerMessageService>();
		service.RepublishDeadLetterMessagesAsync(Arg.Any<IViewerSessionState>(), Arg.Any<IReadOnlyCollection<long>>(), Arg.Any<BusinessRepublishMessageIdStrategy>(), Arg.Any<CancellationToken>())
			.Returns(new DeadLetterOperationResult(true, expectedSequenceNumbers.Length, 0, null));

		// Act
		IResult result = await ViewerEndpointTestContext.ExecuteWithClientSessionAsync(context =>
			RepublishDeadLetterRequestHandler.HandleAsync(context, request, service, CancellationToken.None));

		// Assert
		Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.Ok<RepublishDeadLetterResponse>>(result);
		await service.Received(1).RepublishDeadLetterMessagesAsync(
			Arg.Any<IViewerSessionState>(),
			Arg.Is<IReadOnlyCollection<long>>(sequenceNumbers => sequenceNumbers.SequenceEqual(expectedSequenceNumbers)),
			BusinessRepublishMessageIdStrategy.GuidV7,
			Arg.Any<CancellationToken>());
		await service.DidNotReceive().RepublishDeadLetterMessagesAsync(
			Arg.Any<IViewerSessionState>(),
			Arg.Any<string?>(),
			Arg.Any<long?>(),
			Arg.Any<BusinessRepublishMessageIdStrategy>(),
			Arg.Any<string?>(),
			Arg.Any<int?>(),
			Arg.Any<CancellationToken>());
	}

	[Fact]
	public async Task RepublishDeadLetterRequestHandler_HandleAsync_ValidSequenceNumber_PassesParsedValueToExistingService()
	{
		// Arrange
		RepublishDeadLetterRequest request = new(null, "9223372036854775807", ApiRepublishMessageIdStrategy.GuidV7, null, null);
		IViewerMessageService service = Substitute.For<IViewerMessageService>();
		service.RepublishDeadLetterMessagesAsync(Arg.Any<IViewerSessionState>(), Arg.Any<string?>(), Arg.Any<long?>(), Arg.Any<BusinessRepublishMessageIdStrategy>(), Arg.Any<string?>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
			.Returns(new DeadLetterOperationResult(true, 1, 0, null));

		// Act
		IResult result = await ViewerEndpointTestContext.ExecuteWithClientSessionAsync(context =>
			RepublishDeadLetterRequestHandler.HandleAsync(context, request, service, CancellationToken.None));

		// Assert
		Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.Ok<RepublishDeadLetterResponse>>(result);
		await service.Received(1).RepublishDeadLetterMessagesAsync(
			Arg.Any<IViewerSessionState>(),
			Arg.Is<string?>(messageId => string.IsNullOrEmpty(messageId)),
			long.MaxValue,
			BusinessRepublishMessageIdStrategy.GuidV7,
			Arg.Is<string?>(manualMessageId => string.IsNullOrEmpty(manualMessageId)),
			Arg.Any<int?>(),
			Arg.Any<CancellationToken>());
		await service.DidNotReceive().RepublishDeadLetterMessagesAsync(
			Arg.Any<IViewerSessionState>(),
			Arg.Any<IReadOnlyCollection<long>>(),
			Arg.Any<BusinessRepublishMessageIdStrategy>(),
			Arg.Any<CancellationToken>());
	}

	[Theory]
	[InlineData("not-a-number")]
	[InlineData("9223372036854775808")]
	public async Task RepublishDeadLetterRequestHandler_HandleAsync_InvalidSequenceNumber_ReturnsBadRequestWithoutCallingService(string sequenceNumber)
	{
		// Arrange
		RepublishDeadLetterRequest request = new(null, sequenceNumber, ApiRepublishMessageIdStrategy.Guid, null, null);
		IViewerMessageService service = Substitute.For<IViewerMessageService>();

		// Act
		IResult result = await RepublishDeadLetterRequestHandler.HandleAsync(new DefaultHttpContext(), request, service, CancellationToken.None);

		// Assert
		Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
		Assert.Empty(service.ReceivedCalls());
	}

	[Theory]
	[InlineData(null, true)]
	[InlineData("not-a-number", false)]
	[InlineData("9223372036854775808", false)]
	[InlineData("0", false)]
	[InlineData("-1", false)]
	public async Task RepublishDeadLetterRequestHandler_HandleAsync_InvalidSequenceNumbers_ReturnsBadRequestWithoutCallingService(string? sequenceNumber, bool emptyList)
	{
		// Arrange
		IReadOnlyList<string> sequenceNumbers = emptyList ? Array.Empty<string>() : [sequenceNumber!];
		RepublishDeadLetterRequest request = new(null, null, ApiRepublishMessageIdStrategy.Guid, null, null, sequenceNumbers);
		IViewerMessageService service = Substitute.For<IViewerMessageService>();

		// Act
		IResult result = await RepublishDeadLetterRequestHandler.HandleAsync(new DefaultHttpContext(), request, service, CancellationToken.None);

		// Assert
		Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
		Assert.Empty(service.ReceivedCalls());
	}

	[Theory]
	[InlineData("message-id", null)]
	[InlineData(null, "42")]
	public async Task RepublishDeadLetterRequestHandler_HandleAsync_ConflictingSelectors_ReturnsBadRequestWithoutCallingService(string? messageId, string? sequenceNumber)
	{
		// Arrange
		RepublishDeadLetterRequest request = new(messageId, sequenceNumber, ApiRepublishMessageIdStrategy.Guid, null, null, ["41"]);
		IViewerMessageService service = Substitute.For<IViewerMessageService>();

		// Act
		IResult result = await RepublishDeadLetterRequestHandler.HandleAsync(new DefaultHttpContext(), request, service, CancellationToken.None);

		// Assert
		Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
		Assert.Empty(service.ReceivedCalls());
	}

	[Fact]
	public async Task RepublishDeadLetterRequestHandler_HandleAsync_ManualSelectedSet_ReturnsBadRequestWithoutCallingService()
	{
		// Arrange
		RepublishDeadLetterRequest request = new(null, null, ApiRepublishMessageIdStrategy.Manual, "manual-id", null, ["41"]);
		IViewerMessageService service = Substitute.For<IViewerMessageService>();

		// Act
		IResult result = await RepublishDeadLetterRequestHandler.HandleAsync(new DefaultHttpContext(), request, service, CancellationToken.None);

		// Assert
		Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
		Assert.Empty(service.ReceivedCalls());
	}

	[Fact]
	public async Task RepublishDeadLetterRequestHandler_HandleAsync_SequenceNumbersOmitted_PreservesBulkServiceCall()
	{
		// Arrange
		RepublishDeadLetterRequest request = new(null, null, ApiRepublishMessageIdStrategy.KeepOriginal, null, null);
		IViewerMessageService service = Substitute.For<IViewerMessageService>();
		service.RepublishDeadLetterMessagesAsync(Arg.Any<IViewerSessionState>(), Arg.Any<string?>(), Arg.Any<long?>(), Arg.Any<BusinessRepublishMessageIdStrategy>(), Arg.Any<string?>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
			.Returns(new DeadLetterOperationResult(true, 0, 0, null));

		// Act
		IResult result = await ViewerEndpointTestContext.ExecuteWithClientSessionAsync(context =>
			RepublishDeadLetterRequestHandler.HandleAsync(context, request, service, CancellationToken.None));

		// Assert
		Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.Ok<RepublishDeadLetterResponse>>(result);
		await service.Received(1).RepublishDeadLetterMessagesAsync(
			Arg.Any<IViewerSessionState>(),
			Arg.Is<string?>(messageId => string.IsNullOrEmpty(messageId)),
			Arg.Is<long?>(sequenceNumber => !sequenceNumber.HasValue),
			BusinessRepublishMessageIdStrategy.KeepOriginal,
			Arg.Is<string?>(manualMessageId => string.IsNullOrEmpty(manualMessageId)),
			Arg.Is<int?>(maxCount => !maxCount.HasValue),
			Arg.Any<CancellationToken>());
	}
}
