# Route an incoming order

This example describes a proposed rule for a queue worker. The team can review how it should handle invalid orders before implementing the rule. The branches are author-defined.

```brownpants-flow
flowchart order-routing
node queue start "New order"
node check decision "Valid?"
node done end "Accepted"
node hold end "On hold"
edge queue -> check
edge check -> done label "yes"
edge check -> hold label "no"
```

From the repository root, render the chart with the [Midnight theme](../themes/midnight.json).

```sh
dotnet run --project src/BrownPants.Cli -- diagram . docs/flows/order-routing.md --direction left-to-right --theme-file docs/themes/midnight.json --output TestResults/orders.png
```

[View the PNG](order-routing.png) · [Edit in diagrams.net](order-routing.drawio) · [Chart guide](../charts.md)
