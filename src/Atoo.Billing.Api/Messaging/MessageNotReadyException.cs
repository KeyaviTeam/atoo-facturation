namespace Atoo.Billing.Api.Messaging;

/// <summary>
/// Le message arrive trop tôt (le compte de sa réservation n'est pas encore
/// ouvert) : il est remis en file pour être retenté.
/// </summary>
public sealed class MessageNotReadyException(string reason) : Exception(reason);
