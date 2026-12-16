USE QuotesDb;
GO

SELECT
    XEventData.XEvent.value(
        '(@timestamp)[1]', 'datetime2'
    ) AS DeadlockTime,

    XEventData.XEvent.query(
        '(data/value/deadlock)[1]'
    ) AS DeadlockGraph

FROM sys.dm_xe_session_targets AS T

INNER JOIN sys.dm_xe_sessions AS S
    ON S.address = T.event_session_address

CROSS APPLY
    (SELECT CAST(T.target_data AS XML) AS TargetData) AS D

CROSS APPLY D.TargetData.nodes(
    '/RingBufferTarget/event[@name="xml_deadlock_report"]'
) AS XEventData(XEvent)

WHERE S.name = 'system_health'
  AND T.target_name = 'ring_buffer';
GO