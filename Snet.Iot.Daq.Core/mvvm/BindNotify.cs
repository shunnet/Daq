using CommunityToolkit.Mvvm.ComponentModel;
using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Snet.Iot.Daq.Core.mvvm
{
    /// <summary>
    /// 绑定通知对象基类，基于 ObservableObject。<br/>
    /// 提供基于表达式的动态属性存储机制，无需手动定义后备字段。<br/>
    /// 内部使用并发属性包存储属性值；读取无需锁，复合更新使用短锁保持旧值比较一致。
    /// </summary>
    public class BindNotify : ObservableObject
    {
        #region 字典属性包

        /// <summary>
        /// 每个模型各有一个属性包。写入已由实例锁串行化，无需按 CPU 核数再为每个点位创建多组锁。<br/>
        /// 初始容量覆盖常用地址字段，较大模型由并发字典自动扩容，读取仍无需获取写锁。<br/>
        /// 必须 JsonIgnore：序列化选项 IncludeFields=true 会序列化私有字段，<br/>
        /// 属性包内含 Parent 等对象引用（属性级 JsonIgnore 对字典内值无效），会导致循环引用序列化递归爆炸
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore]
        [Newtonsoft.Json.JsonIgnore]
        private readonly ConcurrentDictionary<string, object?> _propertyBag = new(concurrencyLevel: 1, capacity: 11, StringComparer.Ordinal);

        /// <summary>
        /// 用于保护属性包读写操作的同步锁对象，避免在 lock 中使用 PropertyBag 自身（防止外部引用干扰）
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore]
        [Newtonsoft.Json.JsonIgnore]
        private readonly object _propertyBagLock = new();

        /// <summary>
        /// 并发属性包，用于动态存储所有属性值；空值同样保留为已设置的属性。
        /// </summary>
        private ConcurrentDictionary<string, object?> PropertyBag => _propertyBag;

        #endregion

        #region 属性访问核心方法

        /// <summary>
        /// 获取指定属性名称的值。<br/>
        /// 若属性尚未设置，则返回类型 T 的默认值。<br/>
        /// 通过并发字典取得某个时刻的完整值，不与其他属性的读取争用同步锁。
        /// </summary>
        /// <typeparam name="T">属性值类型</typeparam>
        /// <param name="propertyName">属性名称</param>
        /// <returns>属性值，若不存在则返回 default(T)</returns>
        private T GetPropertyCore<T>(string propertyName)
        {
            return PropertyBag.TryGetValue(propertyName, out var value) ? (T)value! : default!;
        }

        /// <summary>
        /// 设置属性值，并在值发生变化时触发属性变更通知。<br/>
        /// 通过 lock 保护字典读写操作，确保线程安全。<br/>
        /// 使用 EqualityComparer 比较新旧值，避免不必要的通知。
        /// </summary>
        /// <typeparam name="T">属性值类型</typeparam>
        /// <param name="propertyName">属性名称</param>
        /// <param name="value">新值</param>
        /// <param name="oldValue">输出参数，返回设置前的旧值</param>
        /// <returns>如果值发生了变化返回 true，否则返回 false</returns>
        protected virtual bool SetPropertyCore<T>(string propertyName, T value, out T oldValue)
        {
            VerifyAccess();

            lock (_propertyBagLock)
            {
                oldValue = default!;
                if (PropertyBag.TryGetValue(propertyName, out object? val) && val is not null)
                {
                    oldValue = (T)val;
                }

                if (EqualityComparer<T>.Default.Equals(oldValue, value))
                    return false;

                PropertyBag[propertyName] = value;
            }

            OnPropertyChanged(propertyName);
            return true;
        }

        /// <summary>
        /// 设置属性值，值变化后执行无参回调。<br/>
        /// 内部委托给 SetPropertyCore 完成值设置和通知，额外触发回调。
        /// </summary>
        /// <typeparam name="T">属性值类型</typeparam>
        /// <param name="propertyName">属性名称</param>
        /// <param name="value">新值</param>
        /// <param name="changedCallback">值变化后执行的回调（可为 null）</param>
        /// <returns>如果值发生了变化返回 true，否则返回 false</returns>
        private bool SetPropertyCore<T>(string propertyName, T value, Action? changedCallback)
        {
            var result = SetPropertyCore(propertyName, value, out _);
            if (result)
                changedCallback?.Invoke();
            return result;
        }

        /// <summary>
        /// 设置属性值，值变化后执行带旧值参数的回调。<br/>
        /// 内部委托给 SetPropertyCore 完成值设置和通知，额外传递旧值触发回调。
        /// </summary>
        /// <typeparam name="T">属性值类型</typeparam>
        /// <param name="propertyName">属性名称</param>
        /// <param name="value">新值</param>
        /// <param name="changedCallback">值变化后执行的回调，参数为变更前的旧值（可为 null）</param>
        /// <returns>如果值发生了变化返回 true，否则返回 false</returns>
        private bool SetPropertyCore<T>(string propertyName, T value, Action<T>? changedCallback)
        {
            var result = SetPropertyCore(propertyName, value, out T oldValue);
            if (result)
                changedCallback?.Invoke(oldValue);
            return result;
        }

        /// <summary>
        /// 可重写的访问验证逻辑（默认无操作）。<br/>
        /// 子类可在此实现线程亲和性检查（如 WPF Dispatcher 检查）。
        /// </summary>
        protected virtual void VerifyAccess() { }

        #endregion

        #region 表达式支持

        /// <summary>
        /// 获取 Lambda 表达式中引用的属性名称。<br/>
        /// 用于替代硬编码的属性名字符串，提供编译期安全性。
        /// </summary>
        /// <typeparam name="T">属性值类型</typeparam>
        /// <param name="expression">指向属性的 Lambda 表达式（如 () => PropertyName）</param>
        /// <returns>属性名称字符串</returns>
        private static string GetPropertyName<T>(Expression<Func<T>> expression)
        {
            return GetPropertyNameFast(expression);
        }

        /// <summary>
        /// 从 Lambda 表达式中快速提取属性名。<br/>
        /// 支持 VB.NET 编译器生成的 $VB$Local_ 前缀自动剥离。
        /// </summary>
        /// <param name="expression">Lambda 表达式</param>
        /// <returns>属性名称字符串</returns>
        /// <exception cref="ArgumentException">当表达式体不是成员访问表达式时抛出</exception>
        private static string GetPropertyNameFast(LambdaExpression expression)
        {
            if (expression.Body is not MemberExpression memberExpression)
            {
                throw new ArgumentException("表达式体应为成员访问表达式", nameof(expression));
            }

            MemberInfo member = memberExpression.Member;
            const string VbLocalPrefix = "$VB$Local_";

            // 修正 VB.NET 编译器局部变量前缀
            if (member.MemberType == MemberTypes.Field &&
                member.Name.StartsWith(VbLocalPrefix, StringComparison.Ordinal))
            {
                return member.Name[VbLocalPrefix.Length..];
            }

            return member.Name;
        }

        #endregion

        #region 封装的属性访问方法（推荐调用方式）

        /// <summary>
        /// 获取属性值（通过表达式指定属性）。<br/>
        /// 从内部属性包中读取指定属性的当前值。
        /// </summary>
        /// <typeparam name="T">属性值类型</typeparam>
        /// <param name="expression">指向属性的 Lambda 表达式</param>
        /// <returns>属性当前值</returns>
        protected T GetProperty<T>(Expression<Func<T>> expression)
        {
            return GetPropertyCore<T>(GetPropertyName(expression));
        }

        /// <summary>
        /// 高频属性在自身 getter 内直接读取。编译器提供与原表达式相同的属性名，避免批量处理时反复创建表达式树。
        /// 保留原表达式入口和属性包，原有 setter、变更回调及序列化均沿用同一个键。
        /// </summary>
        /// <typeparam name="T">属性声明的类型。</typeparam>
        /// <param name="propertyName">由编译器填入当前属性名。</param>
        /// <returns>尚未赋值时与原入口一样返回该类型的默认值。</returns>
        protected T GetBoundValue<T>([CallerMemberName] string propertyName = "") => GetPropertyCore<T>(propertyName);

        /// <summary>
        /// 批量建立运行快照时按调用属性名写入，复用既有访问检查、相等判定、同步和通知。
        /// 需要额外回调的属性继续使用原有 SetProperty 重载。
        /// </summary>
        /// <typeparam name="T">属性声明的类型。</typeparam>
        /// <param name="value">要写入的属性值。</param>
        /// <param name="propertyName">由编译器填入当前属性名，与读取使用同一键。</param>
        /// <returns>值发生变化并发出通知时返回 true。</returns>
        protected bool SetBoundValue<T>(T value, [CallerMemberName] string propertyName = "")
            => SetPropertyCore(propertyName, value, out _);

        /// <summary>
        /// 设置属性值，仅触发属性更改通知（无回调）。
        /// </summary>
        /// <typeparam name="T">属性值类型</typeparam>
        /// <param name="expression">指向属性的 Lambda 表达式</param>
        /// <param name="value">新值</param>
        /// <returns>如果值发生了变化返回 true，否则返回 false</returns>
        protected bool SetProperty<T>(Expression<Func<T>> expression, T value)
        {
            return SetProperty(expression, value, changedCallback: (Action?)null);
        }

        /// <summary>
        /// 设置属性值，值变化后执行带旧值参数的回调。
        /// </summary>
        /// <typeparam name="T">属性值类型</typeparam>
        /// <param name="expression">指向属性的 Lambda 表达式</param>
        /// <param name="value">新值</param>
        /// <param name="changedCallback">值变化后的回调，参数为旧值</param>
        /// <returns>如果值发生了变化返回 true，否则返回 false</returns>
        protected bool SetProperty<T>(Expression<Func<T>> expression, T value, Action<T> changedCallback)
        {
            return SetPropertyCore(GetPropertyName(expression), value, changedCallback);
        }

        /// <summary>
        /// 设置属性值，值变化后执行无参回调。
        /// </summary>
        /// <typeparam name="T">属性值类型</typeparam>
        /// <param name="expression">指向属性的 Lambda 表达式</param>
        /// <param name="value">新值</param>
        /// <param name="changedCallback">值变化后的回调</param>
        /// <returns>如果值发生了变化返回 true，否则返回 false</returns>
        protected bool SetProperty<T>(Expression<Func<T>> expression, T value, Action? changedCallback)
        {
            return SetPropertyCore(GetPropertyName(expression), value, changedCallback);
        }
        #endregion
    }
}
