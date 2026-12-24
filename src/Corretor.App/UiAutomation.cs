using System.Runtime.InteropServices;

namespace Corretor.App;

// Interfaces COM da UI Automation, a API de acessibilidade do Windows.
// A ordem dos métodos precisa ser a do Windows; os "_" só ocupam o lugar dos que não usamos.

[ComImport, Guid("ff48dba4-60ef-4201-aa87-54103eef594e")]
internal class CUIAutomation;

[ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomation
{
    void _CompareElements();
    void _CompareRuntimeIds();
    void _GetRootElement();
    void _ElementFromHandle();
    void _ElementFromPoint();
    void GetFocusedElement(out IUIAutomationElement? element);
}

[ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationElement
{
    void _SetFocus();
    void _GetRuntimeId();
    void _FindFirst();
    void _FindAll();
    void _FindFirstBuildCache();
    void _FindAllBuildCache();
    void _BuildUpdatedCache();
    void GetCurrentPropertyValue(int propertyId, [MarshalAs(UnmanagedType.Struct)] out object value);
    void _GetCurrentPropertyValueEx();
    void _GetCachedPropertyValue();
    void _GetCachedPropertyValueEx();
    void _GetCurrentPatternAs();
    void _GetCachedPatternAs();
    void GetCurrentPattern(int patternId, [MarshalAs(UnmanagedType.IUnknown)] out object? pattern);
}

[ComImport, Guid("32eba289-3583-42c9-9c59-3b6d9a1e9b6a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationTextPattern
{
    void _RangeFromPoint();
    void _RangeFromChild();
    void GetSelection(out IUIAutomationTextRangeArray? ranges);
}

[ComImport, Guid("ce4ae76a-e717-4c98-81ea-47371d028eb6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationTextRangeArray
{
    void GetLength(out int length);
    void GetElement(int index, out IUIAutomationTextRange? range);
}

[ComImport, Guid("a543cc6a-f4ae-494b-8239-c814481187a8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationTextRange
{
    void Clone(out IUIAutomationTextRange range);
    void _Compare();
    void _CompareEndpoints();
    void _ExpandToEnclosingUnit();
    void _FindAttribute();
    void _FindText();
    void _GetAttributeValue();
    void GetBoundingRectangles([MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_R8)] out double[]? rectangles);
    void _GetEnclosingElement();
    void GetText(int maxLength, [MarshalAs(UnmanagedType.BStr)] out string text);
    void _Move();
    void MoveEndpointByUnit(int endpoint, int unit, int count, out int moved);
}
