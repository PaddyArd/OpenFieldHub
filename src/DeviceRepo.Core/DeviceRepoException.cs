namespace DeviceRepo.Core;

/// <summary>An expected failure with a message that is safe to show to the user.</summary>
public class DeviceRepoException(string message) : Exception(message);

public sealed class NotFoundException(string message) : DeviceRepoException(message);
