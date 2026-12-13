namespace ServiceBusViewer.Api.Endpoints.Viewer.Settle;

using System.Diagnostics.CodeAnalysis;
using ServiceBusViewer.Business.Viewer.Contracts.Models;

/// <summary>Requests that the viewer complete, abandon, or dead-letter the displayed message.</summary>
/// <param name="Action">The required action to apply to the displayed peek-locked message.</param>
public sealed record SettleRequest(SettleAction Action);

/// <summary>Specifies how the viewer should settle a peek-locked message.</summary>
public enum SettleAction
{
	/// <summary>Indicates that no settlement action was supplied.</summary>
	Unspecified = 0,

	// Keep combined values distinct from each action so the validator rejects combined enum names.
	/// <summary>Removes the message from the entity.</summary>
	Complete = 1,

	/// <summary>Releases the message for delivery again.</summary>
	Abandon = 2,

	/// <summary>Moves the message to the entity's dead-letter queue.</summary>
	DeadLetter = 4
}

/// <summary>Validates the action specified by a <see cref="SettleRequest"/>.</summary>
internal static class SettleRequestValidator
{
	/// <summary>Checks whether the request specifies a supported settlement action.</summary>
	/// <param name="request">The settlement request to validate.</param>
	/// <param name="errors">The validation errors when the request is invalid.</param>
	/// <returns><c>true</c> when the request specifies a supported action.</returns>
	public static bool Validate(SettleRequest request, [NotNullWhen(false)] out IReadOnlyDictionary<string, string[]>? errors)
	{
		string? error = request.Action switch {
			SettleAction.Complete or SettleAction.Abandon or SettleAction.DeadLetter => null,
			SettleAction.Unspecified => "Action is required.",
			_ => "Action must be complete, abandon, or deadLetter."
		};

		errors = error is not null
			? new Dictionary<string, string[]> { ["action"] = [error] }
			: null;

		return errors is null;
	}
}

/// <summary>Maps API settlement actions to their business equivalents.</summary>
internal static class SettleActionMapper
{
	/// <summary>Returns the business settlement operation for the given API action.</summary>
	/// <param name="action">The API settlement action.</param>
	/// <returns>The corresponding business settlement operation.</returns>
	/// <exception cref="ArgumentOutOfRangeException">The action is unsupported.</exception>
	internal static MessageSettlement ToBusinessModel(SettleAction action)
		=> action switch {
			SettleAction.Complete => MessageSettlement.Complete,
			SettleAction.Abandon => MessageSettlement.Abandon,
			SettleAction.DeadLetter => MessageSettlement.DeadLetter,
			_ => throw new ArgumentOutOfRangeException(nameof(action), "Unsupported settlement action.")
		};
}
