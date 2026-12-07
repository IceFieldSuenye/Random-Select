using System;
using System.Collections.Generic;
using System.Linq;

namespace RandomDrawer
{
    /// <summary>
    /// 抽取报告的聚合统计（3.79.1-Snapshot-3）。
    /// 边读历史边累计，内存只与「间隔出现的不同抽数」有关，不再把几万条明细全部留在内存里。
    /// 原来的 AnalyzeHsr / AnalyzeBa 都是对 data.Entries 做全量遍历，明细一多就会把界面卡死。
    /// </summary>
    public sealed class GachaStats
    {
        /// <summary>出金（三星）总数。</summary>
        public int GoldCount { get; private set; }

        /// <summary>命中 UP 的次数。</summary>
        public int UpCount { get; private set; }

        /// <summary>最长的连续 UP 次数。</summary>
        public int MaxConsecutiveUp { get; private set; }

        /// <summary>是否出现过同一发十连里两个金。</summary>
        public bool HasDoubleGoldInTen { get; private set; }

        /// <summary>小保底样本数（上一次出金是 UP 或这是第一个金）。</summary>
        public int PitySamples { get; private set; }

        /// <summary>小保底里歪掉的次数。</summary>
        public int LoseCount { get; private set; }

        // ---------- 出金间隔（只统计第 2 个及以后的出金） ----------
        private readonly Dictionary<int, int> _intervalHist = new Dictionary<int, int>();
        private int _intervalCount;
        private long _intervalSum;
        private double _intervalSumSq;
        private int _minInterval = int.MaxValue;
        private int _maxInterval = int.MinValue;
        private List<int> _modes;

        private bool? _prevIsUp;
        private int _upRun;
        private int _prevCumulative;

        /// <summary>记录一次出金。必须按历史记录的时间顺序调用。</summary>
        public void Add(GachaReportEntry entry)
        {
            if (entry == null) return;

            GoldCount++;

            if (entry.IsUp)
            {
                UpCount++;
                _upRun++;
                if (_upRun > MaxConsecutiveUp) MaxConsecutiveUp = _upRun;
            }
            else
            {
                _upRun = 0;
            }

            // 小保底：上一个金是 UP（或这是第一个金）时，本次出金才是一次真正的 50/50 小保底。
            bool isPity = _prevIsUp != false;
            if (isPity)
            {
                PitySamples++;
                if (!entry.IsUp) LoseCount++;
            }
            _prevIsUp = entry.IsUp;

            // 出金间隔：第一个金没有「间隔」可言。
            if (GoldCount > 1 && entry.Pulls >= 0)
            {
                int interval = entry.Pulls;
                _intervalCount++;
                _intervalSum += interval;
                _intervalSumSq += (double)interval * interval;
                if (interval < _minInterval) _minInterval = interval;
                if (interval > _maxInterval) _maxInterval = interval;
                if (_intervalHist.TryGetValue(interval, out int count)) _intervalHist[interval] = count + 1;
                else _intervalHist[interval] = 1;
                _modes = null;
            }

            // 同一发十连里两个金：累计抽数按 1 开始编号，(Cumulative - 1) / 10 是十连序号。
            if (_prevCumulative > 0 && entry.Cumulative > 0
                && (entry.Cumulative - 1) / 10 == (_prevCumulative - 1) / 10)
            {
                HasDoubleGoldInTen = true;
            }
            _prevCumulative = entry.Cumulative > 0 ? entry.Cumulative : 0;
        }

        public int IntervalCount => _intervalCount;

        public double? AverageInterval => _intervalCount > 0 ? (double)_intervalSum / _intervalCount : (double?)null;

        public int? MinInterval => _intervalCount > 0 ? _minInterval : (int?)null;

        public int? MaxInterval => _intervalCount > 0 ? _maxInterval : (int?)null;

        /// <summary>中位数：按直方图从小到大累计，内存只与不同间隔值的个数有关。</summary>
        public double? MedianInterval
        {
            get
            {
                if (_intervalCount <= 0) return null;
                int left = (_intervalCount - 1) / 2;
                int right = _intervalCount / 2;
                int seen = 0;
                int? leftValue = null, rightValue = null;
                foreach (var kv in _intervalHist.OrderBy(k => k.Key))
                {
                    int next = seen + kv.Value;
                    if (leftValue == null && left < next) leftValue = kv.Key;
                    if (right < next) { rightValue = kv.Key; break; }
                    seen = next;
                }
                if (leftValue == null) leftValue = _maxInterval;
                if (rightValue == null) rightValue = _maxInterval;
                return (leftValue.Value + rightValue.Value) / 2.0;
            }
        }

        /// <summary>标准差（总体标准差，与旧实现一致：除以 n）。</summary>
        public double? StdDevInterval
        {
            get
            {
                if (_intervalCount < 2) return null;
                double avg = (double)_intervalSum / _intervalCount;
                double variance = _intervalSumSq / _intervalCount - avg * avg;
                if (variance < 0) variance = 0;
                return Math.Sqrt(variance);
            }
        }

        /// <summary>众数：出现次数最多的间隔值（可能有多个）。</summary>
        public IReadOnlyList<int> Modes
        {
            get
            {
                if (_modes != null) return _modes;
                if (_intervalHist.Count == 0) { _modes = new List<int>(); return _modes; }

                int max = _intervalHist.Values.Max();
                _modes = _intervalHist.Where(kv => kv.Value == max).Select(kv => kv.Key).OrderBy(k => k).ToList();
                return _modes;
            }
        }
    }
}