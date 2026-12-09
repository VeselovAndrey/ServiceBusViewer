namespace ServiceBusViewer.UnitTests.Api.Endpoints.Viewer.DropDeadLetters;

using Microsoft.AspNetCore.Http;
using NSubstitute;
using ServiceBusViewer.Api.Endpoints.Viewer.DropDeadLetters;
using ServiceBusViewer.Business.Viewer.Contracts;
using ServiceBusViewer.Business.Viewer.Contracts.ServiceBus;
using ServiceBusViewer.Business.Viewer.Dependencies;
using ServiceBusViewer.UnitTests.TestSupport;
using Xunit;

public sealed class DropDeadLettersRequestHandlerTests
{
	[Fact]
	public async Task DropDeadLettersRequestHandler_HandleAsync_ValidSequenceNumbers_PassesExactLongValuesToSelectedSetService()
	{
		// Arrange
		long[] expectedSequenceNumbers = [9007199254740993, long.MaxValue];
		DropDeadLettersRequest request = new(null, null, null, ["9007199254740993", "9223372036854775807"]);
		IViewerMessageService service = Substitute.For<IViewerMessageService>();
		service.DropDeadLetterMessagesAsync(Arg.Any<IViewerSessionState>(), Arg.Any<IReadOnlyCollection<long>>(), Arg.Any<CancellationToken>())
			.Returns(new DeadLetterOperationResult(true, expectedSequenceNumbers.Length, 0, null));

		// Act
		IResult result = await ViewerEndpointTestContext.ExecuteWithClientSessionAsync(context =>
			DropDeadLettersRequestHandler.HandleAsync(context, request, service, CancellationToken.None));

		// Assert
		Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.Ok<DropDeadLettersResponse>>(result);
		await service.Received(1).DropDeadLetterMessagesAsync(
			Arg.Any<IViewerSessionState>(),
			Arg.Is<IReadOnlyCollection<long>>(sequenceNumbers => sequenceNumbers.SequenceEqual(expectedSequenceNumbers)),
			Arg.Any<CancellationToken>());
		await service.DidNotReceive().DropDeadLetterMessagesAsync(
			Arg.Any<IViewerSessionState>(),
			Arg.Any<string?>(),
			Arg.Any<long?>(),
			Arg.Any<int?>(),
			Arg.Any<CancellationToken>());
	}

	[Fact]
	public async Task DropDeadLettersRequestHandler_HandleAsync_ValidSequenceNumber_PassesParsedValueToExistingService()
	{
		// Arrange
		DropDeadLettersRequest request = new(null, "9223372036854775807", null);
		IViewerMessageService service = Substitute.For<IViewerMessageService>();
		service.DropDeadLetterMessagesAsync(Arg.Any<IViewerSessionState>(), Arg.Any<string?>(), Arg.Any<long?>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
			.Returns(new DeadLetterOperationResult(true, 1, 0, null));

		// Act
		IResult result = await ViewerEndpointTestContext.ExecuteWithClientSessionAsync(context =>
			DropDeadLettersRequestHandler.HandleAsync(context, request, service, CancellationToken.None));

		// Assert
		Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.Ok<DropDeadLettersResponse>>(result);
		await service.Received(1).DropDeadLetterMessagesAsync(
			Arg.Any<IViewerSessionState>(),
			Arg.Is<string?>(messageId => string.IsNullOrEmpty(messageId)),
			long.MaxValue,
			Arg.Any<int?>(),
			Arg.Any<CancellationToken>());
		await service.DidNotReceive().DropDeadLetterMessagesAsync(
			Arg.Any<IViewerSessionState>(),
			Arg.Any<IReadOnlyCollection<long>>(),
			Arg.Any<CancellationToken>());
	}

	[Theory]
	[InlineData("not-a-number")]
	[InlineData("9223372036854775808")]
	public async Task DropDeadLettersRequestHandler_HandleAsync_InvalidSequenceNumber_ReturnsBadRequestWithoutCallingService(string sequenceNumber)
	{
		// Arrange
		DropDeadLettersRequest request = new(null, sequenceNumber, null);
		IViewerMessageService service = Substitute.For<IViewerMessageService>();

		// Act
		IResult result = await DropDeadLettersRequestHandler.HandleAsync(new DefaultHttpContext(), request, service, CancellationToken.None);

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
	public async Task DropDeadLettersRequestHandler_HandleAsync_InvalidSequenceNumbers_ReturnsBadRequestWithoutCallingService(string? sequenceNumber, bool emptyList)
	{
		// Arrange
		IReadOnlyList<string> sequenceNumbers = emptyList ? Array.Empty<string>() : [sequenceNumber!];
		DropDeadLettersRequest request = new(null, null, null, sequenceNumbers);
		IViewerMessageService service = Substitute.For<IViewerMessageService>();

		// Act
		IResult result = await DropDeadLettersRequestHandler.HandleAsync(new DefaultHttpContext(), request, service, CancellationToken.None);

		// Assert
		Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
		Assert.Empty(service.ReceivedCalls());
	}

	[Theory]
	[InlineData("message-id", null)]
	[InlineData(null, "42")]
	public async Task DropDeadLettersRequestHandler_HandleAsync_ConflictingSelectors_ReturnsBadRequestWithoutCallingService(string? messageId, string? sequenceNumber)
	{
		// Arrange
		DropDeadLettersRequest request = new(messageId, sequenceNumber, null, ["41"]);
		IViewerMessageService service = Substitute.For<IViewerMessageService>();

		// Act
		IResult result = await DropDeadLettersRequestHandler.HandleAsync(new DefaultHttpContext(), request, service, CancellationToken.None);

		// Assert
		Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
		Assert.Empty(service.ReceivedCalls());
	}

	[Fact]
	public async Task DropDeadLettersRequestHandler_HandleAsync_SequenceNumbersOmitted_PreservesBulkServiceCall()
	{
		// Arrange
		DropDeadLettersRequest request = new(null, null, null);
		IViewerMessageService service = Substitute.For<IViewerMessageService>();
		service.DropDeadLetterMessagesAsync(Arg.Any<IViewerSessionState>(), Arg.Any<string?>(), Arg.Any<long?>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
			.Returns(new DeadLetterOperationResult(true, 0, 0, null));

		// Act
		IResult result = await ViewerEndpointTestContext.ExecuteWithClientSessionAsync(context =>
			DropDeadLettersRequestHandler.HandleAsync(context, request, service, CancellationToken.None));

		// Assert
		Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.Ok<DropDeadLettersResponse>>(result);
		await service.Received(1).DropDeadLetterMessagesAsync(
			Arg.Any<IViewerSessionState>(),
			Arg.Is<string?>(messageId => string.IsNullOrEmpty(messageId)),
			Arg.Is<long?>(sequenceNumber => !sequenceNumber.HasValue),
			Arg.Is<int?>(maxCount => !maxCount.HasValue),
			Arg.Any<CancellationToken>());
	}
}
