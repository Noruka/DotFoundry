namespace DotFoundry.Tables;

/// <summary>
/// Campo de texto que guarda el código de un usuario de la plataforma
/// (punto 11 del plan SaaS, 15/10/2026): el comercial de una cuenta, el usuario de un agente. La
/// ficha lo edita con un desplegable de usuarios, al validar se comprueba que el usuario existe (y se pasa a mayúsculas)
/// y un filtro <c>%me</c> sobre él es «yo» (<see cref="Extensions.ICurrentUser.UserCode"/>). También en un campo
/// calculado que trae un código de usuario de otra tabla. En un campo que no es texto, o con <c>[TableRelation]</c>, es
/// el error <c>DF0087</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class UserCodeAttribute : Attribute;
