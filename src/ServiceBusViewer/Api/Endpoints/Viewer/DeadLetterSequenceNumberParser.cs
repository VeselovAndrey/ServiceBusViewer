namespace ServiceBusViewer.Api.Endpoints.Viewer;

using System.Globalization;

internal static class DeadLetterSequenceNumberParser
{
	public static bool TryParse(IReadOnlyList<string> sequenceNumberStrings, out long[] sequenceNumbers)
	{
		long[] parsedSequenceNumbers = new long[sequenceNumberStrings.Count];
		for (int index = 0; index < sequenceNumberStrings.Count; index++) {
			string? sequenceNumberString = sequenceNumberStrings[index];
			if (string.IsNullOrEmpty(sequenceNumberString) ||
				!long.TryParse(sequenceNumberString, NumberStyles.None, CultureInfo.InvariantCulture, out long sequenceNumber) ||
				sequenceNumber <= 0) {
				sequenceNumbers = [];
				return false;
			}

			parsedSequenceNumbers[index] = sequenceNumber;
		}

		sequenceNumbers = parsedSequenceNumbers;
		return sequenceNumbers.Length > 0;
	}
}
