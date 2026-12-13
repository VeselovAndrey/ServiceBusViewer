namespace ServiceBusViewer.Api.Endpoints.Viewer.RepublishDeadLetter;

using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using ServiceBusViewer.Api.Endpoints.Viewer;

/// <summary>
/// Request to republish one dead-lettered message, an explicitly identified set of messages, or the whole dead-letter queue to its original entity.
/// </summary>
/// <param name="MessageId">Id of the single dead-lettered message to republish, or null to republish every dead-lettered message.</param>
/// <param name="SequenceNumber">Exact broker sequence number of the single dead-lettered message to republish, serialized as a string to preserve 64-bit
/// values; when set it selects exactly one message independently of its message id. It cannot be combined with SequenceNumbers. Null retains the message-id or bulk behavior.</param>
/// <param name="Strategy">Message id strategy (KeepOriginal, AutoGenerate, Guid, GuidV7, or Manual), bound case-insensitively from its JSON string value.</param>
/// <param name="ManualMessageId">The manually provided message id when the strategy is Manual.</param>
/// <param name="MaxCount">Maximum number of messages a bulk republish processes in this request, or null for an unbounded bulk republish; must be a
/// positive integer when set. Meaningful only for bulk requests (MessageId, SequenceNumber and SequenceNumbers are all null).</param>
/// <param name="SequenceNumbers">Exact broker sequence numbers of the loaded dead-letter messages, each serialized as a decimal string to preserve 64-bit
/// values. When non-null, the list selects those messages and cannot be combined with MessageId or SequenceNumber. An empty list is invalid, and the
/// Manual strategy is not supported; null retains existing message-id or bulk behavior.</param>
public sealed record RepublishDeadLetterRequest(
	string? MessageId,
	string? SequenceNumber,
	RepublishMessageIdStrategy? Strategy,
	string? ManualMessageId,
	int? MaxCount,
	IReadOnlyList<string>? SequenceNumbers = null);

/// <summary>Message id strategy for republishing dead-lettered messages; API-bound copy of the business contract enum with identical members.</summary>
public enum RepublishMessageIdStrategy
{
	/// <summary>Keep the original message id; valid only when the republish target does not use duplicate detection.</summary>
	KeepOriginal = 1,

	/// <summary>Let the Service Bus client auto-generate a new message id for each republished copy at send time.</summary>
	AutoGenerate = 2,

	/// <summary>Assign a newly generated random GUID message id to each republished copy.</summary>
	// CA1720 is suppressed because the member name is fixed by the developer-approved User Story 13 contract; see .agents/specs/PROJECT_DECISIONS.md.
#pragma warning disable CA1720
	Guid = 3,
#pragma warning restore CA1720

	/// <summary>Assign a newly generated GUID version 7 message id to each republished copy.</summary>
	GuidV7 = 4,

	/// <summary>Republish with the manually provided message id; single-message republish only.</summary>
	Manual = 5
}

/// <summary>Validates a <see cref="RepublishDeadLetterRequest"/> instance.</summary>
internal static class RepublishDeadLetterRequestValidator
{
	/// <summary>Validates a <see cref="RepublishDeadLetterRequest"/> instance.</summary>
	/// <param name="request">The <see cref="RepublishDeadLetterRequest"/> instance to validate.</param>
	/// <param name="errors">A dictionary of validation errors, if any.</param>
	/// <param name="sequenceNumber">The parsed single sequence number, if supplied and valid.</param>
	/// <param name="sequenceNumbers">The parsed sequence-number set, if supplied and valid.</param>
	/// <returns><c>true</c> if the request is valid; otherwise, <c>false</c>.</returns>
	public static bool Validate(RepublishDeadLetterRequest request, [NotNullWhen(false)] out IReadOnlyDictionary<string, string[]>? errors, out long? sequenceNumber, out long[]? sequenceNumbers)
	{
		Dictionary<string, string[]> local = new();
		sequenceNumber = null;
		sequenceNumbers = null;

		if (request.Strategy is null)
			local[nameof(request.Strategy)] = ["Strategy is required."];

		if (request.SequenceNumber is not null) {
			if (long.TryParse(request.SequenceNumber, out long parsedSequenceNumber))
				sequenceNumber = parsedSequenceNumber;
			else
				local[nameof(request.SequenceNumber)] = ["SequenceNumber must be a valid 64-bit sequence number, or null."];
		}

		List<string> sequenceNumberErrors = [];
		if (request.SequenceNumbers is not null) {
			if (request.SequenceNumbers.Count is 0)
				sequenceNumberErrors.Add("SequenceNumbers must contain at least one sequence number.");
			else if (DeadLetterSequenceNumberParser.TryParse(request.SequenceNumbers, out long[] parsedSequenceNumbers))
				sequenceNumbers = parsedSequenceNumbers;
			else
				sequenceNumberErrors.Add("Each SequenceNumbers item must be a positive 64-bit decimal sequence number.");

			if (request.MessageId is not null || request.SequenceNumber is not null)
				sequenceNumberErrors.Add("SequenceNumbers cannot be combined with MessageId or SequenceNumber.");
		}

		if (request.Strategy is RepublishMessageIdStrategy.Manual) {
			if (request.SequenceNumbers is not null)
				sequenceNumberErrors.Add("The Manual strategy is not supported when republishing selected messages.");
			else if (string.IsNullOrWhiteSpace(request.MessageId))
				local[nameof(request.MessageId)] = ["The manual strategy supports a single message, not a bulk republish."];

			if (string.IsNullOrWhiteSpace(request.ManualMessageId))
				local[nameof(request.ManualMessageId)] = ["A manual message id is required when the strategy is Manual."];
		}

		if (sequenceNumberErrors.Count > 0)
			local[nameof(request.SequenceNumbers)] = [.. sequenceNumberErrors];

		// MaxCount is either null (unbounded, current behavior) or a positive integer; zero and negative values are rejected.
		if (request.MaxCount <= 0)
			local[nameof(request.MaxCount)] = ["MaxCount must be a positive integer, or null for an unbounded bulk republish."];

		errors = local.Count > 0
			? local
			: null;

		return errors is null;
	}
}
