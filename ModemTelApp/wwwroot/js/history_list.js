class HistoryList {
	constructor(options) {
		this.options = options;
		this.data = null;
		this.page = 1;
		this.requestId = 0;
		this.hasFilters = false;
	}

	reset() {
		this.data = null;
		this.page = 1;
		this.requestId++;
	}

	async load(page = 1, isBackground = false) {
		const filters = this.options.getFilters();
		if (filters === null) return;

		const requestId = ++this.requestId;
		this.page = page;
		const { container, pager, url } = this.options;
		if (this.data === null) setHtml(container, skeletonHtml(8));
		if (!isBackground) container.attr("aria-busy", "true");

		try {
			const query = buildQueryString({ ...filters, page: page, pageSize: 25 });
			const data = await sendDashboardRequest("GET", `${typeof url === "function" ? url() : url}?${query}`);
			if (requestId !== this.requestId) return;
			const pageCount = getPageCount(data);
			if (data.items.length === 0 && pageCount > 0 && page > pageCount) {
				this.load(pageCount, isBackground);
				return;
			}
			this.data = data;
			this.page = data.page;
			this.render(Object.values(filters).some((value) => value !== null && value !== "" && value?.length !== 0));
		} catch (error) {
			if (requestId !== this.requestId || (isBackground && this.data !== null)) return;
			this.data = null;
			setHtml(container, errorStateHtml(this.options.errorTitle, error));
			setHtml(pager, "");
			if (this.options.stats) setHtml(this.options.stats, "");
		} finally {
			if (requestId === this.requestId) container.attr("aria-busy", "false");
		}
	}

	redraw() {
		if (this.data !== null) this.render(this.hasFilters);
	}

	render(hasFilters) {
		this.hasFilters = hasFilters;
		const { container, pager, stats, renderTable, renderStats, emptyState } = this.options;
		if (stats) setHtml(stats, renderStats(this.data.totals));
		renderPager(pager, this.data);
		if (this.data.items.length > 0) {
			setHtml(container, renderTable(this.data.items));
			return;
		}
		setHtml(
			container,
			hasFilters
				? stateHtml({
						icon: "search",
						title: "Nothing matches these filters",
						text: "Change or clear the filters to see more.",
						actionHtml: '<button type="button" class="btn btn-secondary" data-action="clear-filters">Clear filters</button>',
					})
				: stateHtml(emptyState),
		);
	}

	refresh() {
		return this.load(this.page, true);
	}

	retry() {
		return this.load(this.page);
	}
}
