namespace ChurnIntelligence.Api.Tenancy;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class RequireTenantAttribute : Attribute;
