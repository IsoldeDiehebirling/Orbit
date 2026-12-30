/* SPDX-License-Identifier: GPL-3.0-only
 * Adapted from Clash Verge Rev v2.6.0, clash-verge-rev/clash-verge-rev
 * src/utils/delay.ts and src/components/proxy/use-filter-sort.ts
 * Commit a5f58a7f5a95eb59cba5e6b7bbe3bb858185c8fd
 * Star Orbit 5.1, 2026-12-30: removed TS types and service imports, read
 * local probe results, compose literal search terms and exact filter tokens,
 * use the local zero sentinel for timeout and preserve Chinese name sorting.
 */
'use strict';
(() => {
  /** Normalizes latency values and the core's non-measurement sentinels. */

  const DEFAULT_DELAY_TIMEOUT = 10000

  const TESTING = -2

  const IMPLAUSIBLE_DELAY = 1e5

  const classifyDelay = (
    delay,
    timeout = DEFAULT_DELAY_TIMEOUT,
  ) => {
    if (!Number.isFinite(delay)) return 'untested'
    if (delay === TESTING) return 'testing'
    if (delay < 0) return 'untested'
    if (delay > IMPLAUSIBLE_DELAY) return 'error'
    if (delay === 0 || delay >= timeout) return 'timeout'
    return 'measured'
  }

  /** Rank separately so sentinel magnitudes cannot outrank real measurements. */
  const rankOf = (state) => {
    switch (state) {
      case 'measured':
        return 0
      case 'timeout':
        return 1
      case 'error':
        return 2
      case 'testing':
        return 3
      case 'untested':
        return 4
    }
  }

  const compareByDelay = (
    a,
    b,
    timeout = DEFAULT_DELAY_TIMEOUT,
  ) => {
    const [aState, bState] = [
      classifyDelay(a, timeout),
      classifyDelay(b, timeout),
    ]
    const rankDifference = rankOf(aState) - rankOf(bState)
    if (rankDifference !== 0) return rankDifference

    if (aState !== 'measured') return 0
    return a - b
  }

  // Recognize complete tokens only. Plain text stays with Orbit’s region,
  // subscription and numeric node matching. User text is never a regex.
  const regex1 = /^delay([=<>])(\d+|timeout|error)$/i
  const regex2 = /^type=(\S+)$/iu
  const rowDelay = proxy => proxy.ms

  function ruleFor(query, readDelay) {
    const res1 = regex1.exec(query)
    if (res1) {
      const symbol = res1[1]
      const symbol2 = res1[2].toLowerCase()
      const value =
        symbol2 === 'error' ? IMPLAUSIBLE_DELAY : symbol2 === 'timeout' ? 0 : +symbol2
      if (!Number.isSafeInteger(value) || (symbol !== '=' && !/^\d+$/.test(symbol2))) return

      return proxy => {
        const delay = readDelay(proxy)

        if (!Number.isFinite(delay) || delay < 0) return false
        if (symbol === '=' && symbol2 === 'error') return delay >= IMPLAUSIBLE_DELAY
        // Orbit reports an unsuccessful probe as zero. A 3500 ms success is still measured.
        if (symbol === '=' && symbol2 === 'timeout') return delay === 0
        if (delay === 0) return symbol === '=' && value === 0
        if (symbol === '=') return delay === value
        if (symbol === '<') return delay <= value
        if (symbol === '>') return delay >= value
        return false
      }
    }

    const res2 = regex2.exec(query)
    if (res2) {
      const type = res2[1].toLowerCase()
      return proxy =>
        (proxy.protocol ?? '').toLowerCase().replace(/\s+/g, '').includes(type)
    }
  }

  function compile(filterText, readDelay = rowDelay) {
    const query = filterText.normalize('NFKC').trim()
    const words = [], rules = [], delays = []
    let hint = ''
    for (const token of query.split(/\s+/u)) {
      if (!token) continue
      const rule = ruleFor(token, readDelay)
      if (rule) {
        rules.push(rule)
        const delay = regex1.exec(token)
        if (delay) {
          const value = delay[2].toLowerCase()
          delays.push(value === 'timeout' || (Number(value) === 0 && delay[1] === '=') ? '未测通'
            : value === 'error' ? '测速错误'
            : ({ '<': '≤', '>': '≥', '=': '=' })[delay[1]] + ' ' + Number(value) + ' ms')
        }
      }
      else {
        words.push(token)
        if (/^delay(?:[=<>])?$/i.test(token)) hint = '试试 delay<150、delay>300 或 delay=timeout'
        if (/^type=$/i.test(token)) hint = '试试 type=vless 或 type=trojan'
      }
    }
    return {
      plain: words.join(' '),
      test: rules.length ? row => rules.every(rule => rule(row)) : null,
      hint,
      summary: delays.length > 2 ? delays.length + ' 项延迟条件' : delays.join(' · '),
    }
  }

  function sortProxies(proxies, sortType = 0, latencyTimeout, readDelay = rowDelay, compareName) {
    if (!proxies) return []
    if (sortType === 0) return proxies

    const effectiveTimeout =
      typeof latencyTimeout === 'number' && latencyTimeout > 0
        ? latencyTimeout
        : DEFAULT_DELAY_TIMEOUT

    if (sortType === 1 && proxies.length > 1) {
      return proxies
        .map((proxy) => ({
          proxy,
          delay: readDelay(proxy),
        }))
        .sort((a, b) => compareByDelay(a.delay, b.delay, effectiveTimeout))
        .map(({ proxy }) => proxy)
    }
    const list = proxies.slice()
    if (sortType !== 1) {
      list.sort(compareName ?? ((a, b) => a.name.localeCompare(b.name)))
    }

    return list
  }

  window.PrismVergeFilter = Object.freeze({ DEFAULT_DELAY_TIMEOUT, classifyDelay, compareByDelay, compile, sortProxies })
})();
