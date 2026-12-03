using System.Text.Json;
using Inkstone.Core.Services;

namespace Inkstone.Desktop;

internal static class FanqieBrowserFillScript
{
    private static readonly JsonSerializerOptions ResultJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public static string Create(string title, string content)
    {
        var payload = JsonSerializer.Serialize(new { title, content });
        return $$"""
(() => {
const payload = {{payload}};
const visible = element => {
  const rect = element.getBoundingClientRect();
  const style = getComputedStyle(element);
  return rect.width > 0 && rect.height > 0 && style.visibility !== 'hidden' && style.display !== 'none';
};
const metadata = element => {
  const labels = element.labels ? Array.from(element.labels).map(label => label.innerText || '').join(' ') : '';
  const labelledBy = element.getAttribute('aria-labelledby');
  const labelledText = labelledBy ? labelledBy.split(/\s+/).map(id => document.getElementById(id)?.innerText || '').join(' ') : '';
  const parent = element.closest('[class*=form], [class*=Form], [class*=field], [class*=Field]');
  return [element.getAttribute('aria-label'), element.getAttribute('placeholder'), element.getAttribute('title'),
    element.getAttribute('name'), element.id, labels, labelledText,
    parent ? (parent.innerText || '').slice(0, 100) : ''].filter(Boolean).join(' ').toLowerCase();
};
const controls = Array.from(document.querySelectorAll('input:not([type=hidden]):not([type=password]), textarea, [contenteditable=true], [role=textbox]')).filter(visible);
const scoreTitle = element => {
  const text = metadata(element);
  if (/搜索|search|作品|小说|book|novel|简介|description/.test(text)) return -100;
  let score = 0;
  if (/章节标题|章节名称|章名|chapter.{0,8}title|title.{0,8}chapter/.test(text)) score += 12;
  else if (/标题|title/.test(text)) score += 5;
  if (element instanceof HTMLInputElement) score += 1;
  return score;
};
const scoreContent = element => {
  const text = metadata(element);
  if (/作品简介|简介|摘要|搜索|search|description|summary|书名|小说名称/.test(text)) return -100;
  if (/章节标题|章节名称|chapter.{0,8}title|标题/.test(text)) return -100;
  let score = 0;
  if (/章节正文|正文内容|章节内容|正文|chapter.{0,8}content/.test(text)) score += 12;
  else if (/content|body|内容/.test(text)) score += 5;
  if (element.isContentEditable || element.getAttribute('role') === 'textbox' || element instanceof HTMLTextAreaElement) score += 2;
  const rect = element.getBoundingClientRect();
  if (rect.height > 90 || rect.width > 420) score += 2;
  if (element.maxLength > 0 && element.maxLength < 500) score -= 5;
  return score;
};
const choose = (candidates, scoreOf, allowSingle) => {
  const ranked = candidates.map(element => ({ element, score: scoreOf(element) }))
    .filter(item => item.score >= 0).sort((a, b) => b.score - a.score);
  if (!ranked.length) return null;
  if (ranked.length === 1) return allowSingle || ranked[0].score >= 5 ? ranked[0].element : null;
  if (ranked[0].score - ranked[1].score < 2) return null;
  return ranked[0].element;
};
const titleControl = choose(controls.filter(element => element instanceof HTMLInputElement || element instanceof HTMLTextAreaElement), scoreTitle, true);
const bodyControls = controls.filter(element => element !== titleControl
  && (element.isContentEditable || element.getAttribute('role') === 'textbox' || element instanceof HTMLTextAreaElement)
  && !element.parentElement?.closest('[contenteditable=true]'));
const bodyControl = choose(bodyControls, scoreContent, bodyControls.length === 1);
if (!titleControl || !bodyControl) {
  return { success: false, message: '未能唯一识别章节标题和正文输入框。请先打开番茄的章节编辑页，或检查页面表单后重试。' };
}
const dispatchValue = (element, value) => {
  element.focus();
  if (element.isContentEditable) {
    document.execCommand('selectAll', false, null);
    const inserted = document.execCommand('insertText', false, value);
    if (!inserted) element.textContent = value;
  } else {
    const prototype = element instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
    const setter = Object.getOwnPropertyDescriptor(prototype, 'value')?.set;
    if (setter) setter.call(element, value);
    else element.value = value;
  }
  element.dispatchEvent(new InputEvent('input', { bubbles: true, inputType: 'insertText', data: value }));
  element.dispatchEvent(new Event('change', { bubbles: true }));
};
dispatchValue(titleControl, payload.title);
dispatchValue(bodyControl, payload.content);
return { success: true, message: '标题和正文已填入。脚本不会点击发布；请在番茄页面检查后手动确认。' };
})()
""";
    }

    public static FanqieBrowserFillResult? ParseResult(string? json) =>
        string.IsNullOrWhiteSpace(json)
            ? null
            : JsonSerializer.Deserialize<FanqieBrowserFillResult>(json, ResultJsonOptions);
}

internal sealed class FanqieBrowserFillResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
}
