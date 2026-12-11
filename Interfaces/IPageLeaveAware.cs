namespace RandomDrawer
{
    /// <summary>
    /// 页面被移出导航宿主时调用。
    /// 与 <see cref="IPageAnimation.PlayExitAnimation"/> 不同：本契约不依赖动画回调，
    /// 动画禁用、切换看门狗兜底等路径也必须调用；实现必须幂等。
    /// </summary>
    public interface IPageLeaveAware
    {
        void OnPageLeave();
    }
}
