using DotFoundry.Tables;

namespace DotFoundry.Pages;

/// <summary>
/// The page declares rules and change reactions for the fields the user edits on it, with the same builder as a table
/// (<see cref="IValidations{TEntity}"/>) plus the overloads that receive a <see cref="PageContext"/>, which can show
/// messages and ask the user. <typeparamref name="TEntity"/> is the page's table. Implemented by a list, list part, card
/// or worksheet page, or by a page extension (<see cref="ExtendsPageAttribute"/>) to add rules to the page it extends.
/// <para>
/// They only run when the user changes a field on that page, after the table's rules: never from the API, a job, code or
/// another page, and not when the row is saved. Business rules that must always hold belong to the table.
/// </para>
/// </summary>
public interface IPageValidations<TEntity> where TEntity : TableEntity
{
    static abstract void Validations(ValidationBuilder<TEntity> validations);
}
