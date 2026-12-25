# 004 — Handle EWS list fields at their documented level

Microsoft documents that FindItem sends the display name for a message sender or calendar organizer and can omit the address. A calendar summary can also lack attendee details. AQS date predicates operate at calendar-date granularity in the documented examples.

Request the documented sent-representing SMTP property for mail summaries. Keep missing address and attendee data nullable in the internal model. Use an exact directory address or alias match for mailbox identification and fail on ambiguity. When EWS omits a message’s receive timestamp, use the sent or created timestamp if available. The Phase 2 MCP tools must obtain the additional fields promised by the public contract, including calendar details and precise date filtering for AQS searches.

These decisions preserve the MCP contract and leave the deployment-specific behavior for recorded fixtures and the approved smoke test. [FindItem limits](https://learn.microsoft.com/en-us/exchange/client-developer/web-service-reference/finditem-operation) · [Sent-representing SMTP property](https://learn.microsoft.com/en-us/openspecs/exchange_server_protocols/ms-oxprops/03690c3c-cdf9-48b8-ad2e-f4b681bbeb1b) · [AQS date predicates](https://learn.microsoft.com/en-us/exchange/client-developer/exchange-web-services/how-to-perform-an-aqs-search-by-using-ews-in-exchange)
