namespace redb.Route.Core;

/// <summary>
/// Marks an endpoint option as a group of options, written <c>group.member=value</c> on the URI: Apache Camel's prefixed
/// options, such as the mail component's <c>searchTerm.subject=...</c>. The property's type is a class with a public
/// parameterless constructor whose public settable properties are the members; the binder creates the group when the
/// URI names one of them. A member the group does not have is refused when the endpoint is created, naming the group and
/// its members. A [<see cref="SensitiveAttribute"/>] member is masked as <c>group.member</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = true)]
public sealed class OptionGroupAttribute : Attribute;

/// <summary>
/// Marks the one member of an <see cref="OptionGroupAttribute">option group</see> that the bare <c>group=value</c> binds:
/// Camel's <c>searchTerm=#bean</c> beside <c>searchTerm.subject=...</c>. Without such a member the bare name is refused.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = true)]
public sealed class OptionGroupValueAttribute : Attribute;
