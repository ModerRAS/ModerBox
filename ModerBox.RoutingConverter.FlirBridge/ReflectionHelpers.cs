using System;
using System.Globalization;
using System.Linq;
using System.Reflection;

namespace ModerBox.RoutingConverter.FlirBridge;

internal static class ReflectionHelpers
{
    public static PropertyInfo FindProperty(Type type, string name)
    {
        PropertyInfo exact = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        if (exact != null && exact.GetIndexParameters().Length == 0) return exact;
        foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length == 0 && string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) return property;
        }
        return null;
    }

    public static object GetPropertyValue(object target, string name)
    {
        if (target == null) throw new InvalidOperationException("Cannot read property " + name + " from a null object.");
        PropertyInfo property = FindProperty(target.GetType(), name);
        if (property == null || !property.CanRead) throw new MissingMemberException(target.GetType().FullName, name);
        try { return property.GetValue(target, null); }
        catch (TargetInvocationException ex)
        {
            throw new InvalidOperationException("Reading property " + name + " failed: " + (ex.InnerException == null ? ex.Message : ex.InnerException.Message), ex.InnerException ?? ex);
        }
    }

    public static object GetPropertyValueOrNull(object target, string name)
    {
        if (target == null) return null;
        PropertyInfo property = FindProperty(target.GetType(), name);
        if (property == null || !property.CanRead) return null;
        try { return property.GetValue(target, null); }
        catch { return null; }
    }

    public static double GetDouble(object target, string name)
    {
        object value = GetPropertyValue(target, name);
        if (value == null) throw new InvalidOperationException("Property " + name + " is null.");
        return Convert.ToDouble(value, CultureInfo.InvariantCulture);
    }

    public static double GetDoubleOrZero(object target, string name)
    {
        object value = GetPropertyValueOrNull(target, name);
        if (value == null) return 0d;
        return Convert.ToDouble(value, CultureInfo.InvariantCulture);
    }

    public static int GetInt(object target, string name)
    {
        object value = GetPropertyValue(target, name);
        if (value == null) throw new InvalidOperationException("Property " + name + " is null.");
        return Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    public static string GetStringOrEmpty(object target, string name)
    {
        object value = GetPropertyValueOrNull(target, name);
        if (value == null) return string.Empty;
        return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
    }

    public static object InvokeNoArg(object target, string name)
    {
        if (target == null) throw new InvalidOperationException("Cannot call " + name + " on a null object.");
        MethodInfo method = target.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase) && m.GetParameters().Length == 0);
        if (method == null) throw new MissingMethodException(target.GetType().FullName, name);
        try { return method.Invoke(target, null); }
        catch (TargetInvocationException ex)
        {
            throw new InvalidOperationException("Calling " + name + " failed: " + (ex.InnerException == null ? ex.Message : ex.InnerException.Message), ex.InnerException ?? ex);
        }
    }
}
