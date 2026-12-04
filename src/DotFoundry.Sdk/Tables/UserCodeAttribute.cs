namespace DotFoundry.Tables;

/// <summary>
/// Text field that stores the code of a platform user: the salesperson of an account, the user of an agent. The card
/// edits it with a user dropdown, validation checks that the user exists (and uppercases it), and a <c>%me</c> filter
/// on it means "me" (<see cref="Extensions.ICurrentUser.UserCode"/>). Also valid on a FlowField that brings a user code
/// from another table. On a non-text field, or together with <c>[TableRelation]</c>, it is error <c>DF0087</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class UserCodeAttribute : Attribute;
